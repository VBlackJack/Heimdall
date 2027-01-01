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

using System.ComponentModel;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Heimdall.Core.Security;

/// <summary>
/// Overall TLS configuration grade (A+ is best, F is worst, T is unreachable).
/// </summary>
public enum TlsGrade
{
    APlus,
    A,
    B,
    C,
    D,
    F,
    T
}

/// <summary>
/// Rating category for a TLS protocol version.
/// </summary>
public enum TlsProtocolRating
{
    Strong,
    Weak,
    Critical
}

/// <summary>
/// Strength classification for a cipher suite.
/// </summary>
public enum CipherStrength
{
    Strong,
    Acceptable,
    Weak
}

/// <summary>
/// Outcome of probing a TLS protocol version or cipher suite.
/// </summary>
public enum TlsProbeStatus
{
    NotSupported,
    Supported,
    NotTested
}

/// <summary>
/// Severity level for a TLS audit finding.
/// </summary>
public enum TlsFindingSeverity
{
    Pass,
    Info,
    Warning,
    Critical
}

/// <summary>
/// Definition of a TLS protocol version to probe.
/// </summary>
public sealed class TlsProtocolDefinition
{
    public required string Name { get; init; }
    public required SslProtocols Protocol { get; init; }
    public required TlsProtocolRating Rating { get; init; }
}

/// <summary>
/// Result of a single protocol version test.
/// </summary>
public sealed class TlsProtocolTestResult
{
    public required string Name { get; init; }

    public bool Supported => Status == TlsProbeStatus.Supported;

    public required TlsProbeStatus Status { get; init; }

    public required TlsProtocolRating Rating { get; init; }
}

/// <summary>
/// Result of probing weak cipher suites at a supported TLS/SSL protocol version.
/// </summary>
public sealed record TlsWeakCipherProbeResult(IReadOnlyList<ushort> AcceptedSuites, bool Completed)
{
    public static TlsWeakCipherProbeResult NotTested { get; } = new([], false);
}

/// <summary>
/// Result of a cipher suite probe with classification details.
/// </summary>
public sealed class TlsCipherInfo
{
    public required string SuiteName { get; init; }
    public required CipherStrength Strength { get; init; }
    public required string KeyExchange { get; init; }
    public required string Authentication { get; init; }
    public required string Encryption { get; init; }
}

/// <summary>
/// A single finding from the TLS audit.
/// </summary>
public sealed class TlsAuditFinding
{
    public required TlsFindingSeverity Severity { get; init; }
    public required string Message { get; init; }
}

/// <summary>
/// Summary of a server certificate's key properties.
/// </summary>
public sealed class TlsCertificateSummary
{
    public required string Subject { get; init; }
    public required string Issuer { get; init; }
    public required DateTime NotAfter { get; init; }
    public required int KeySizeBits { get; init; }
}

/// <summary>
/// Pure analysis engine for TLS/SSL server audits.
/// Contains protocol definitions, cipher classification, grading,
/// findings generation, report building, and direct SslStream probing.
/// Thread-safe, stateless.
/// </summary>
public static class TlsAuditEngine
{
    public static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(10);
    public const int DefaultTlsPort = 443;
    private const int SecEUnsupportedFunction = unchecked((int)0x80090302);
    private const string OpenSslZeroCipherSentinel = "0000";
    private const string OpenSslNoneSentinel = "NONE";
    private const string OpenSslParenNoneSentinel = "(NONE)";

#pragma warning disable CA5397, CS0618, SYSLIB0039
    /// <summary>Protocol versions to test, from weakest to strongest.</summary>
    public static IReadOnlyList<TlsProtocolDefinition> ProtocolDefinitions { get; } =
    [
        new() { Name = "SSL 3.0", Protocol = SslProtocols.Ssl3, Rating = TlsProtocolRating.Critical },
        new() { Name = "TLS 1.0", Protocol = SslProtocols.Tls, Rating = TlsProtocolRating.Weak },
        new() { Name = "TLS 1.1", Protocol = SslProtocols.Tls11, Rating = TlsProtocolRating.Weak },
        new() { Name = "TLS 1.2", Protocol = SslProtocols.Tls12, Rating = TlsProtocolRating.Strong },
        new() { Name = "TLS 1.3", Protocol = SslProtocols.Tls13, Rating = TlsProtocolRating.Strong }
    ];
#pragma warning restore CA5397, CS0618, SYSLIB0039

    /// <summary>Known TLS 1.2 cipher suites to probe.</summary>
    public static IReadOnlyList<TlsCipherSuite> KnownTls12CipherSuites { get; } =
    [
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_RSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_RSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA256,
        TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA256,
        TlsCipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA,
        TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA384,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA384,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_CBC_SHA256,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_CBC_SHA256,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_CBC_SHA,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_CBC_SHA,
        TlsCipherSuite.TLS_RSA_WITH_3DES_EDE_CBC_SHA,
        TlsCipherSuite.TLS_RSA_WITH_RC4_128_SHA,
        TlsCipherSuite.TLS_RSA_WITH_RC4_128_MD5
    ];

    /// <summary>Maps .NET TlsCipherSuite enum to OpenSSL cipher names (for tunnel mode).</summary>
    public static IReadOnlyDictionary<TlsCipherSuite, string> OpenSslCipherNames { get; } =
        new Dictionary<TlsCipherSuite, string>
        {
            [TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384] = "ECDHE-RSA-AES256-GCM-SHA384",
            [TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256] = "ECDHE-RSA-AES128-GCM-SHA256",
            [TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384] = "ECDHE-ECDSA-AES256-GCM-SHA384",
            [TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256] = "ECDHE-ECDSA-AES128-GCM-SHA256",
            [TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_GCM_SHA384] = "DHE-RSA-AES256-GCM-SHA384",
            [TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_GCM_SHA256] = "DHE-RSA-AES128-GCM-SHA256",
            [TlsCipherSuite.TLS_RSA_WITH_AES_256_GCM_SHA384] = "AES256-GCM-SHA384",
            [TlsCipherSuite.TLS_RSA_WITH_AES_128_GCM_SHA256] = "AES128-GCM-SHA256",
            [TlsCipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA256] = "AES256-SHA256",
            [TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA256] = "AES128-SHA256",
            [TlsCipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA] = "AES256-SHA",
            [TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA] = "AES128-SHA",
            [TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA384] = "ECDHE-RSA-AES256-SHA384",
            [TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256] = "ECDHE-RSA-AES128-SHA256",
            [TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA] = "ECDHE-RSA-AES256-SHA",
            [TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA] = "ECDHE-RSA-AES128-SHA",
            [TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA384] = "ECDHE-ECDSA-AES256-SHA384",
            [TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA256] = "ECDHE-ECDSA-AES128-SHA256",
            [TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA] = "ECDHE-ECDSA-AES256-SHA",
            [TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA] = "ECDHE-ECDSA-AES128-SHA",
            [TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_CBC_SHA256] = "DHE-RSA-AES256-SHA256",
            [TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_CBC_SHA256] = "DHE-RSA-AES128-SHA256",
            [TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_CBC_SHA] = "DHE-RSA-AES256-SHA",
            [TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_CBC_SHA] = "DHE-RSA-AES128-SHA",
            [TlsCipherSuite.TLS_RSA_WITH_3DES_EDE_CBC_SHA] = "DES-CBC3-SHA",
            [TlsCipherSuite.TLS_RSA_WITH_RC4_128_SHA] = "RC4-SHA",
            [TlsCipherSuite.TLS_RSA_WITH_RC4_128_MD5] = "RC4-MD5"
        };

    /// <summary>
    /// Classifies a cipher suite into strength, key exchange, authentication,
    /// and encryption components.
    /// </summary>
    public static (CipherStrength Strength, string KeyExchange, string Authentication, string Encryption) ClassifyCipher(
        TlsCipherSuite suite)
        => ClassifyCipher(suite.ToString());

    /// <summary>
    /// Classifies a cipher suite name into strength, key exchange, authentication,
    /// and encryption components.
    /// </summary>
    public static (CipherStrength Strength, string KeyExchange, string Authentication, string Encryption) ClassifyCipher(
        string suiteName)
    {
        var name = suiteName ?? string.Empty;
        var kx = "RSA";
        var auth = "RSA";
        var enc = "Unknown";
        var strength = CipherStrength.Acceptable;

        if (name.Contains("ECDHE", StringComparison.Ordinal))
            kx = "ECDHE";
        else if (name.Contains("ECDH_anon", StringComparison.OrdinalIgnoreCase))
            kx = "ECDH-anon";
        else if (name.Contains("DHE", StringComparison.Ordinal))
            kx = "DHE";
        else if (name.Contains("DH_anon", StringComparison.OrdinalIgnoreCase))
            kx = "DH-anon";

        if (name.Contains("anon", StringComparison.OrdinalIgnoreCase))
            auth = "Anon";
        else if (name.Contains("ECDSA", StringComparison.Ordinal))
            auth = "ECDSA";
        else if (name.Contains("DSS", StringComparison.Ordinal))
            auth = "DSS";

        if (name.Contains("NULL", StringComparison.OrdinalIgnoreCase))
            enc = "NULL";
        else if (name.Contains("AES_256_GCM", StringComparison.Ordinal))
            enc = "AES-256-GCM";
        else if (name.Contains("AES_128_GCM", StringComparison.Ordinal))
            enc = "AES-128-GCM";
        else if (name.Contains("AES_256_CBC", StringComparison.Ordinal))
            enc = "AES-256-CBC";
        else if (name.Contains("AES_128_CBC", StringComparison.Ordinal))
            enc = "AES-128-CBC";
        else if (name.Contains("3DES", StringComparison.OrdinalIgnoreCase))
            enc = "3DES-CBC";
        else if (name.Contains("DES40", StringComparison.OrdinalIgnoreCase))
            enc = "DES40-CBC";
        else if (name.Contains("DES", StringComparison.OrdinalIgnoreCase))
            enc = "DES-CBC";
        else if (name.Contains("RC4", StringComparison.OrdinalIgnoreCase))
            enc = "RC4";
        else if (name.Contains("RC2", StringComparison.OrdinalIgnoreCase))
            enc = "RC2-CBC";
        else if (name.Contains("AES", StringComparison.OrdinalIgnoreCase))
            enc = "AES";

        var isWeak = name.Contains("RC4", StringComparison.OrdinalIgnoreCase)
            || name.Contains("RC2", StringComparison.OrdinalIgnoreCase)
            || name.Contains("3DES", StringComparison.OrdinalIgnoreCase)
            || name.Contains("DES", StringComparison.OrdinalIgnoreCase)
            || name.Contains("NULL", StringComparison.OrdinalIgnoreCase)
            || name.Contains("EXPORT", StringComparison.OrdinalIgnoreCase)
            || name.Contains("anon", StringComparison.OrdinalIgnoreCase);

        if (isWeak)
            strength = CipherStrength.Weak;
        else if ((kx == "ECDHE" || kx == "DHE") && enc.Contains("GCM", StringComparison.Ordinal))
            strength = CipherStrength.Strong;

        return (strength, kx, auth, enc);
    }

    /// <summary>
    /// Calculates the overall TLS grade based on protocol support and cipher analysis.
    /// When cipher suites could not be tested, the grade is capped at A.
    /// </summary>
    public static TlsGrade CalculateGrade(
        IReadOnlyList<TlsProtocolTestResult> protocols,
        IReadOnlyList<TlsCipherInfo> ciphers,
        bool ciphersTested = true)
    {
        var ssl3 = protocols.Any(p => p is { Name: "SSL 3.0", Supported: true });
        var tls10 = protocols.Any(p => p is { Name: "TLS 1.0", Supported: true });
        var tls11 = protocols.Any(p => p is { Name: "TLS 1.1", Supported: true });
        var tls12 = protocols.Any(p => p is { Name: "TLS 1.2", Supported: true });
        var tls13 = protocols.Any(p => p is { Name: "TLS 1.3", Supported: true });

        var oldVersionUntested = UntestedOldVersions(protocols).Count > 0;

        var hasWeakCiphers = ciphers.Any(c =>
            c.Strength == CipherStrength.Weak
            || c.SuiteName.Contains("3DES", StringComparison.Ordinal)
            || c.SuiteName.Contains("RC4", StringComparison.Ordinal));

        var hasCbcCiphers = ciphers.Any(c => c.SuiteName.Contains("CBC", StringComparison.Ordinal));

        var hasNonPfs = ciphers.Any(c =>
            !c.SuiteName.Contains("ECDHE", StringComparison.Ordinal)
            && !c.SuiteName.Contains("DHE", StringComparison.Ordinal));

        if (ssl3) return TlsGrade.F;
        if (hasWeakCiphers) return TlsGrade.D;
        if (tls10 || tls11) return TlsGrade.C;
        if (hasCbcCiphers) return TlsGrade.B;
        if (tls12 && tls13 && !hasNonPfs) return ciphersTested && !oldVersionUntested ? TlsGrade.APlus : TlsGrade.A;
        if (tls12 || tls13) return TlsGrade.A;
        return TlsGrade.T;
    }

    /// <summary>The versions before TLS 1.2 whose probe gave no answer either way.</summary>
    private static List<string> UntestedOldVersions(IReadOnlyList<TlsProtocolTestResult> protocols) =>
        protocols
            .Where(p => p is { Name: "SSL 3.0" or "TLS 1.0" or "TLS 1.1", Status: TlsProbeStatus.NotTested })
            .Select(p => p.Name)
            .ToList();

    /// <summary>
    /// Builds the list of audit findings based on protocol and cipher results.
    /// </summary>
    public static List<TlsAuditFinding> BuildFindings(
        IReadOnlyList<TlsProtocolTestResult> protocols,
        IReadOnlyList<TlsCipherInfo> ciphers,
        Func<string, string>? localize = null,
        bool ciphersTested = true)
    {
        var findings = new List<TlsAuditFinding>();

        if (protocols.Any(p => p is { Name: "SSL 3.0", Supported: true }))
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Critical,
                Message = L(localize, "ToolTlsAuditFindingSsl3")
            });
        }

        if (protocols.Any(p => p is { Name: "TLS 1.0", Supported: true }))
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Warning,
                Message = L(localize, "ToolTlsAuditFindingTls10")
            });
        }

        if (protocols.Any(p => p is { Name: "TLS 1.1", Supported: true }))
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Warning,
                Message = L(localize, "ToolTlsAuditFindingTls11")
            });
        }

        var untestedOld = UntestedOldVersions(protocols);
        if (untestedOld.Count > 0)
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Warning,
                Message = string.Format(
                    L(localize, "ToolTlsAuditFindingOldVersionsNotTested"), string.Join(", ", untestedOld))
            });
        }

        var tls13Result = protocols.FirstOrDefault(p => p.Name == "TLS 1.3");
        if (tls13Result is { Status: TlsProbeStatus.NotTested })
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Warning,
                Message = L(localize, "ToolTlsAuditFindingTls13NotTested")
            });
        }
        else if (tls13Result is not { Supported: true })
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Info,
                Message = L(localize, "ToolTlsAuditFindingNoTls13")
            });
        }

        if (!ciphersTested)
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Warning,
                Message = L(localize, "ToolTlsAuditFindingCiphersNotTested")
            });
        }

        var weakCiphers = ciphers.Where(c =>
            c.Strength == CipherStrength.Weak
            || c.SuiteName.Contains("3DES", StringComparison.Ordinal)
            || c.SuiteName.Contains("RC4", StringComparison.Ordinal));

        foreach (var weakCipher in weakCiphers)
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Critical,
                Message = string.Format(L(localize, "ToolTlsAuditFindingWeakCipher"), weakCipher.SuiteName)
            });
        }

        var nonPfsCiphers = ciphers.Where(c =>
            !c.SuiteName.Contains("ECDHE", StringComparison.Ordinal)
            && !c.SuiteName.Contains("DHE", StringComparison.Ordinal));

        if (nonPfsCiphers.Any())
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Info,
                Message = L(localize, "ToolTlsAuditFindingNoPfs")
            });
        }

        if (findings.Count == 0)
        {
            findings.Add(new TlsAuditFinding
            {
                Severity = TlsFindingSeverity.Pass,
                Message = L(localize, "ToolTlsAuditFindingAllGood")
            });
        }

        return findings;
    }

    /// <summary>
    /// Builds a plain-text report suitable for clipboard copy.
    /// </summary>
    public static string BuildReportText(
        TlsGrade grade,
        IReadOnlyList<TlsProtocolTestResult> protocols,
        IReadOnlyList<TlsCipherInfo> ciphers,
        TlsCertificateSummary? cert,
        IReadOnlyList<TlsAuditFinding> findings,
        string host,
        int port,
        Func<string, string>? localize = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(L(localize, "ToolTlsAuditReportTitle"), host, port));
        sb.AppendLine(string.Format(L(localize, "ToolTlsAuditReportGrade"), GradeToString(grade)));
        sb.AppendLine();

        sb.AppendLine(L(localize, "ToolTlsAuditReportProtocols"));
        foreach (var protocol in protocols)
        {
            var statusLabel = protocol.Status switch
            {
                TlsProbeStatus.Supported => L(localize, "ToolTlsAuditSupported"),
                TlsProbeStatus.NotTested => L(localize, "ToolTlsAuditNotTested"),
                _ => L(localize, "ToolTlsAuditNotSupported")
            };
            sb.AppendLine($"  {protocol.Name}: {statusLabel}");
        }
        sb.AppendLine();

        if (ciphers.Count > 0)
        {
            sb.AppendLine(L(localize, "ToolTlsAuditReportCiphers"));
            foreach (var cipher in ciphers)
            {
                sb.AppendLine($"  {cipher.SuiteName}  [{cipher.KeyExchange}/{cipher.Authentication}/{cipher.Encryption}]");
            }
            sb.AppendLine();
        }

        if (cert is not null)
        {
            sb.AppendLine(L(localize, "ToolTlsAuditReportCert"));
            sb.AppendLine($"  {L(localize, "ToolTlsAuditCertSubject")}: {cert.Subject}");
            sb.AppendLine($"  {L(localize, "ToolTlsAuditCertIssuer")}: {cert.Issuer}");
            sb.AppendLine($"  {L(localize, "ToolTlsAuditCertExpires")}: {cert.NotAfter:yyyy-MM-dd HH:mm:ss UTC}");
            if (cert.KeySizeBits > 0)
            {
                sb.AppendLine(
                    $"  {L(localize, "ToolTlsAuditCertKeySize")}: {string.Format(L(localize, "ToolTlsAuditBits"), cert.KeySizeBits)}");
            }
            sb.AppendLine();
        }

        if (findings.Count > 0)
        {
            sb.AppendLine(L(localize, "ToolTlsAuditReportFindings"));
            foreach (var finding in findings)
            {
                var icon = finding.Severity switch
                {
                    TlsFindingSeverity.Pass => "\u2714",
                    TlsFindingSeverity.Info => "\u2139",
                    TlsFindingSeverity.Warning => "\u26A0",
                    TlsFindingSeverity.Critical => "\u26A0",
                    _ => string.Empty
                };

                sb.AppendLine($"  {icon} {finding.Message}");
            }
        }

        return sb.ToString();
    }

    /// <summary>Converts a TlsGrade enum to its display string.</summary>
    public static string GradeToString(TlsGrade grade) => grade switch
    {
        TlsGrade.APlus => "A+",
        TlsGrade.A => "A",
        TlsGrade.B => "B",
        TlsGrade.C => "C",
        TlsGrade.D => "D",
        TlsGrade.F => "F",
        TlsGrade.T => "T",
        _ => "?"
    };

    /// <summary>
    /// Formats an <see cref="SslProtocols"/> value into a human-readable string.
    /// </summary>
    public static string FormatTlsProtocol(SslProtocols protocol) => protocol switch
    {
        SslProtocols.Tls12 => "TLS 1.2",
        SslProtocols.Tls13 => "TLS 1.3",
#pragma warning disable CA5397, CS0618, SYSLIB0039
        SslProtocols.Tls11 => "TLS 1.1",
        SslProtocols.Tls => "TLS 1.0",
        SslProtocols.Ssl3 => "SSL 3.0",
        SslProtocols.Ssl2 => "SSL 2.0",
#pragma warning restore CA5397, CS0618, SYSLIB0039
        _ => protocol.ToString()
    };

    /// <summary>
    /// Extracts the public key size (in bits) from a certificate.
    /// Returns 0 if the key algorithm is unsupported.
    /// </summary>
    public static int GetPublicKeySize(X509Certificate2 cert)
    {
        try
        {
            using var rsa = cert.GetRSAPublicKey();
            if (rsa is not null)
                return rsa.KeySize;

            using var ecdsa = cert.GetECDsaPublicKey();
            if (ecdsa is not null)
                return ecdsa.KeySize;
        }
        catch (Exception ex)
        {
            Heimdall.Core.Logging.FileLogger.Warn($"[TlsAuditEngine] public key size: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }

        return 0;
    }

    /// <summary>
    /// Builds a cipher info record from a supported cipher suite.
    /// </summary>
    public static TlsCipherInfo BuildCipherInfo(TlsCipherSuite suite)
        => BuildCipherInfo(suite.ToString());

    /// <summary>
    /// Builds a cipher info record from a supported cipher suite name.
    /// </summary>
    public static TlsCipherInfo BuildCipherInfo(string suiteName)
    {
        var (strength, keyExchange, authentication, encryption) = ClassifyCipher(suiteName);
        return new TlsCipherInfo
        {
            SuiteName = suiteName,
            Strength = strength,
            KeyExchange = keyExchange,
            Authentication = authentication,
            Encryption = encryption
        };
    }

    /// <summary>
    /// Builds a weak cipher info record from an accepted weak suite name.
    /// </summary>
    public static TlsCipherInfo BuildWeakCipherInfo(string suiteName)
    {
        var (_, keyExchange, authentication, encryption) = ClassifyCipher(suiteName);
        return new TlsCipherInfo
        {
            SuiteName = suiteName,
            Strength = CipherStrength.Weak,
            KeyExchange = keyExchange,
            Authentication = authentication,
            Encryption = encryption
        };
    }

    /// <summary>
    /// Extracts a summary from an X509 certificate for display/reporting.
    /// </summary>
    public static TlsCertificateSummary ExtractCertificateSummary(X509Certificate2 cert)
    {
        return new TlsCertificateSummary
        {
            Subject = cert.Subject,
            Issuer = cert.Issuer,
            NotAfter = cert.NotAfter.ToUniversalTime(),
            KeySizeBits = GetPublicKeySize(cert)
        };
    }

    /// <summary>
    /// Tests whether a server supports a specific TLS/SSL protocol version.
    /// SSL 3.0, TLS 1.0, and TLS 1.1 are probed with a hand-built ClientHello via
    /// <see cref="TlsHelloProbe"/> so local OS policy does not hide legacy protocol support.
    /// </summary>
    public static async Task<TlsProbeStatus> TestProtocolAsync(
        string host, int port, SslProtocols protocol, CancellationToken ct)
    {
#pragma warning disable CA5397, CS0618, SYSLIB0039
        ushort? wireVersion = protocol switch
        {
            SslProtocols.Ssl3 => TlsHelloProbe.Ssl30,
            SslProtocols.Tls => TlsHelloProbe.Tls10,
            SslProtocols.Tls11 => TlsHelloProbe.Tls11,
            _ => null
        };
#pragma warning restore CA5397, CS0618, SYSLIB0039

        if (wireVersion is { } version)
        {
            var probeResult = await TlsHelloProbe.ProbeAsync(
                host, port, version, TlsHelloProbe.VersionProbeSuites, ConnectionTimeout, ct).ConfigureAwait(false);
            return probeResult.Verdict switch
            {
                TlsHelloVerdict.Accepted => TlsProbeStatus.Supported,
                TlsHelloVerdict.Refused => TlsProbeStatus.NotSupported,
                TlsHelloVerdict.Closed => TlsProbeStatus.NotSupported,
                _ => TlsProbeStatus.NotTested
            };
        }

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ConnectionTimeout);
        CancellationToken probeCt = timeoutCts.Token;

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, probeCt).ConfigureAwait(false);
#pragma warning disable CA5397, CS0618, SYSLIB0039
            using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = protocol
            }, probeCt).ConfigureAwait(false);
#pragma warning restore CA5397, CS0618, SYSLIB0039
            return TlsProbeStatus.Supported;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return TlsProbeStatus.NotTested;
        }
        catch (PlatformNotSupportedException)
        {
            return TlsProbeStatus.NotTested;
        }
        catch (NotSupportedException)
        {
            return TlsProbeStatus.NotTested;
        }
        catch (SocketException)
        {
            return TlsProbeStatus.NotTested;
        }
        catch (Win32Exception ex) when (IsLocalProtocolUnsupported(ex))
        {
            return TlsProbeStatus.NotTested;
        }
        catch (AuthenticationException ex) when (ex.InnerException is Win32Exception win32 && IsLocalProtocolUnsupported(win32))
        {
            return TlsProbeStatus.NotTested;
        }
        catch (AuthenticationException)
        {
            return TlsProbeStatus.NotSupported;
        }
        catch (IOException ex) when (ex.InnerException is SocketException)
        {
            return TlsProbeStatus.NotTested;
        }
        catch (IOException)
        {
            return TlsProbeStatus.NotSupported;
        }
        catch
        {
            return TlsProbeStatus.NotTested;
        }
    }

    /// <summary>
    /// Tests whether a server supports a specific TLS 1.2 cipher suite using
    /// <see cref="TlsHelloProbe"/> so the offer does not depend on the local OS TLS stack.
    /// </summary>
    public static async Task<TlsProbeStatus> TestCipherSuiteAsync(
        string host, int port, TlsCipherSuite suite, CancellationToken ct)
    {
        var wireSuite = (ushort)suite;
        var probeResult = await TlsHelloProbe.ProbeAsync(
            host, port, TlsHelloProbe.Tls12, [wireSuite], ConnectionTimeout, ct).ConfigureAwait(false);

        if (probeResult.CipherSuite == wireSuite)
            return TlsProbeStatus.Supported;

        return probeResult.Verdict switch
        {
            TlsHelloVerdict.Accepted => TlsProbeStatus.NotSupported,
            TlsHelloVerdict.Refused => TlsProbeStatus.NotSupported,
            TlsHelloVerdict.Closed => TlsProbeStatus.NotSupported,
            _ => TlsProbeStatus.NotTested
        };
    }

    /// <summary>
    /// Probes all weak cipher suites from <see cref="TlsHelloProbe.WeakSuites"/> against
    /// a server at the specified protocol version using repeated multi-suite ClientHello offers.
    /// </summary>
    public static async Task<TlsWeakCipherProbeResult> ProbeWeakCipherSuitesAsync(
        string host, int port, SslProtocols protocol, CancellationToken ct)
    {
#pragma warning disable CA5397, CS0618, SYSLIB0039
        ushort? wireVersion = protocol switch
        {
            SslProtocols.Ssl3 => TlsHelloProbe.Ssl30,
            SslProtocols.Tls => TlsHelloProbe.Tls10,
            SslProtocols.Tls11 => TlsHelloProbe.Tls11,
            SslProtocols.Tls12 => TlsHelloProbe.Tls12,
            _ => null
        };
#pragma warning restore CA5397, CS0618, SYSLIB0039

        if (wireVersion is not { } version)
            return TlsWeakCipherProbeResult.NotTested;

        var remaining = TlsHelloProbe.WeakSuites.Keys.ToList();
        var accepted = new List<ushort>();

        while (remaining.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var result = await TlsHelloProbe.ProbeAsync(
                host, port, version, remaining, ConnectionTimeout, ct).ConfigureAwait(false);

            if (result.CipherSuite is { } suite
                && TlsHelloProbe.WeakSuites.ContainsKey(suite)
                && remaining.Remove(suite))
            {
                accepted.Add(suite);
                continue;
            }

            if (result.Verdict == TlsHelloVerdict.Refused || result.Verdict == TlsHelloVerdict.Closed)
                return new TlsWeakCipherProbeResult(accepted, Completed: true);

            return new TlsWeakCipherProbeResult(accepted, Completed: false);
        }

        return new TlsWeakCipherProbeResult(accepted, Completed: true);
    }

    /// <summary>
    /// Parses the output of <c>openssl s_client</c> for a protocol version probe.
    /// Unknown options, client-side policy errors, and connection failures map to
    /// <see cref="TlsProbeStatus.NotTested"/>, never <see cref="TlsProbeStatus.Supported"/>.
    /// </summary>
    public static TlsProbeStatus ParseOpenSslProtocolOutput(string output, SslProtocols expectedProtocol)
    {
        if (string.IsNullOrWhiteSpace(output) || IsOpenSslClientUnsupported(output))
            return TlsProbeStatus.NotTested;

        TryParseOpenSslSessionFields(output, out var negotiatedProtocol, out var negotiatedCipher);

        if (IsValidOpenSslSessionValue(negotiatedProtocol) && IsValidOpenSslSessionValue(negotiatedCipher))
        {
            return OpenSslProtocolMatches(negotiatedProtocol!, expectedProtocol)
                ? TlsProbeStatus.Supported
                : TlsProbeStatus.NotSupported;
        }

        if (HasExplicitNoneSessionValue(negotiatedProtocol) || HasExplicitNoneSessionValue(negotiatedCipher))
            return TlsProbeStatus.NotSupported;

        if (!HasConnectedLine(output))
            return TlsProbeStatus.NotTested;

        return HasOpenSslHandshakeRefusal(output)
            ? TlsProbeStatus.NotSupported
            : TlsProbeStatus.NotTested;
    }

    /// <summary>
    /// Parses the output of <c>openssl s_client</c> for a cipher suite probe.
    /// Unknown options, client-side policy errors, and connection failures map to
    /// <see cref="TlsProbeStatus.NotTested"/>, never <see cref="TlsProbeStatus.Supported"/>.
    /// </summary>
    public static TlsProbeStatus ParseOpenSslCipherOutput(string output, string expectedCipher)
    {
        if (string.IsNullOrWhiteSpace(output)
            || string.IsNullOrWhiteSpace(expectedCipher)
            || IsOpenSslClientUnsupported(output))
        {
            return TlsProbeStatus.NotTested;
        }

        TryParseOpenSslSessionFields(output, out var negotiatedProtocol, out var negotiatedCipher);

        if (IsValidOpenSslSessionValue(negotiatedProtocol) && IsValidOpenSslSessionValue(negotiatedCipher))
        {
            return string.Equals(negotiatedCipher, expectedCipher, StringComparison.OrdinalIgnoreCase)
                ? TlsProbeStatus.Supported
                : TlsProbeStatus.NotSupported;
        }

        if (HasExplicitNoneSessionValue(negotiatedProtocol) || HasExplicitNoneSessionValue(negotiatedCipher))
            return TlsProbeStatus.NotSupported;

        if (!HasConnectedLine(output))
            return TlsProbeStatus.NotTested;

        return HasOpenSslHandshakeRefusal(output)
            ? TlsProbeStatus.NotSupported
            : TlsProbeStatus.NotTested;
    }

    /// <summary>
    /// Retrieves the peer certificate from a direct TLS connection.
    /// </summary>
    public static async Task<X509Certificate2?> RetrieveCertificateAsync(
        string host, int port, CancellationToken ct)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ConnectionTimeout);
        CancellationToken probeCt = timeoutCts.Token;

        X509Certificate? remoteCert = null;

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, probeCt).ConfigureAwait(false);

            using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
            {
                remoteCert = cert;
                return true;
            });

            await ssl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = host },
                probeCt).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return null; // timeout: certificate unavailable, preserve partial audit results
        }

        if (remoteCert is null)
            return null;

        using (remoteCert)
        {
            return new X509Certificate2(remoteCert);
        }
    }

    private static bool IsLocalProtocolUnsupported(Win32Exception ex)
        => ex.NativeErrorCode == SecEUnsupportedFunction || ex.HResult == SecEUnsupportedFunction;

    private static bool IsOpenSslClientUnsupported(string output)
        => output.Contains("unknown option", StringComparison.OrdinalIgnoreCase)
            || output.Contains("unrecognized flag", StringComparison.OrdinalIgnoreCase)
            || output.Contains("command not found", StringComparison.OrdinalIgnoreCase)
            || output.Contains("no protocols available", StringComparison.OrdinalIgnoreCase)
            || output.Contains("no ciphers available", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Error with command:", StringComparison.OrdinalIgnoreCase);

    private static void TryParseOpenSslSessionFields(string output, out string? protocol, out string? cipher)
    {
        protocol = null;
        cipher = null;

        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            var colonIndex = line.IndexOf(':');
            if (colonIndex <= 0)
                continue;

            var key = line[..colonIndex].Trim();
            var value = line[(colonIndex + 1)..].Trim();

            if (key.Equals("Protocol", StringComparison.OrdinalIgnoreCase))
                protocol = value;
            else if (key.Equals("Cipher", StringComparison.OrdinalIgnoreCase))
                cipher = value;
        }
    }

    private static bool IsValidOpenSslSessionValue(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && !value.Equals(OpenSslZeroCipherSentinel, StringComparison.OrdinalIgnoreCase)
            && !value.Equals(OpenSslNoneSentinel, StringComparison.OrdinalIgnoreCase)
            && !value.Equals(OpenSslParenNoneSentinel, StringComparison.OrdinalIgnoreCase);

    private static bool HasExplicitNoneSessionValue(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && (value.Equals(OpenSslZeroCipherSentinel, StringComparison.OrdinalIgnoreCase)
                || value.Equals(OpenSslNoneSentinel, StringComparison.OrdinalIgnoreCase)
                || value.Equals(OpenSslParenNoneSentinel, StringComparison.OrdinalIgnoreCase));

    private static bool HasConnectedLine(string output)
    {
        foreach (var rawLine in output.Split('\n'))
        {
            if (rawLine.TrimStart().StartsWith("CONNECTED", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool HasOpenSslHandshakeRefusal(string output)
        => output.Contains("Cipher is (NONE)", StringComparison.OrdinalIgnoreCase)
            || output.Contains("handshake failure", StringComparison.OrdinalIgnoreCase)
            || output.Contains("wrong version", StringComparison.OrdinalIgnoreCase)
            || output.Contains("unsupported protocol", StringComparison.OrdinalIgnoreCase)
            || output.Contains("alert protocol version", StringComparison.OrdinalIgnoreCase)
            || output.Contains("alert handshake failure", StringComparison.OrdinalIgnoreCase)
            || output.Contains("SSL alert number", StringComparison.OrdinalIgnoreCase)
            || output.Contains("no peer certificate available", StringComparison.OrdinalIgnoreCase)
            || output.Contains("unexpected eof", StringComparison.OrdinalIgnoreCase);

    private static bool OpenSslProtocolMatches(string negotiatedProtocol, SslProtocols expectedProtocol)
    {
#pragma warning disable CA5397, CS0618, SYSLIB0039
        return expectedProtocol switch
        {
            SslProtocols.Ssl3 => negotiatedProtocol.Equals("SSLv3", StringComparison.OrdinalIgnoreCase),
            SslProtocols.Tls => negotiatedProtocol.Equals("TLSv1", StringComparison.OrdinalIgnoreCase)
                || negotiatedProtocol.Equals("TLSv1.0", StringComparison.OrdinalIgnoreCase),
            SslProtocols.Tls11 => negotiatedProtocol.Equals("TLSv1.1", StringComparison.OrdinalIgnoreCase),
            SslProtocols.Tls12 => negotiatedProtocol.Equals("TLSv1.2", StringComparison.OrdinalIgnoreCase),
            SslProtocols.Tls13 => negotiatedProtocol.Equals("TLSv1.3", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
#pragma warning restore CA5397, CS0618, SYSLIB0039
    }

    private static string L(Func<string, string>? localize, string key)
        => localize?.Invoke(key) ?? key;
}
