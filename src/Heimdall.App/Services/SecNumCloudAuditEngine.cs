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

using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Core.Discovery;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// Orchestrates a SecNumCloud-aligned security audit across four chapters
/// (Network, Cryptography, Access Control, Operations) with 15 individual checks.
/// Uses CartographyEngine for host discovery and probes TLS, SSH, SMB, SNMP,
/// HTTP headers, DNS records, and default credentials.
/// </summary>
public sealed class SecNumCloudAuditEngine
{
    // ── Events ───────────────────────────────────────────────────────

    /// <summary>Fires per-host within each audit phase (phaseName, completed, total).</summary>
    public event Action<string, int, int>? PhaseProgress;

    /// <summary>Fires when the engine transitions between major phases.</summary>
    public event Action<string>? StatusChanged;

    /// <summary>Fires after each individual check completes.</summary>
    public event Action<AuditCheck>? CheckCompleted;

    // ── Localization ────────────────────────────────────────────────

    private readonly Func<string, string> _l;

    private readonly ICountLocalizer _countLocalizer;

    /// <summary>The SSH host keys this audit run pinned, and the hosts whose key it refused.</summary>
    private readonly ScanHostKeyPins _hostKeyPins;

    /// <summary>
    /// Initializes a new instance with an optional localization delegate.
    /// When omitted, keys are returned as-is (passthrough).
    /// </summary>
    /// <param name="localize">Maps a key to its text.</param>
    /// <param name="countLocalizer">
    /// Words the counts of the summaries and evidence in the language of <paramref name="localize"/>.
    /// When omitted, counts are worded through <paramref name="localize"/> under the English rule.
    /// </param>
    /// <param name="hostKeyTrust">
    /// The trust store the SSH default-credential check verifies host keys against, read-only.
    /// When omitted, only the keys the audit itself pins are enforced.
    /// </param>
    public SecNumCloudAuditEngine(
        Func<string, string>? localize = null,
        ICountLocalizer? countLocalizer = null,
        IHostKeyTrustService? hostKeyTrust = null)
    {
        _l = localize ?? (key => key);
        _countLocalizer = countLocalizer ?? DelegateCountLocalizer.English(_l);
        _hostKeyPins = new ScanHostKeyPins(hostKeyTrust);
        CipherProbe = ProbeWeakCiphersAsync;
        var httpScanner = new DefaultCredentialScanner(hostKeyTrust: hostKeyTrust, localize: localize);
        HttpBasicProbe = httpScanner.TestHttpBasicAsync;
    }

    /// <summary>The counted host fragment the inventory summaries are composed from.</summary>
    private string CountHosts(int count) =>
        _countLocalizer.FormatCount(count, "AuditCountHostsOne", "AuditCountHosts", count);

    /// <summary>Probes the engine runs against the network; a test replaces them to drive the checks offline.</summary>
    internal Func<string, int, SslProtocols, CancellationToken, Task<bool>> TlsProtocolProbe { get; set; } =
        TestTlsProtocolAsync;

    /// <summary>
    /// Returns the weak cipher suites an endpoint accepted, joined with commas: empty when it refused
    /// them all, null when its answer could not be read.
    /// </summary>
    internal Func<string, int, CancellationToken, Task<string?>> CipherProbe { get; set; }

    internal Func<string, int, bool, CancellationToken, Task<Dictionary<string, string>>> HttpHeadersProbe { get; set; } =
        FetchHttpHeadersAsync;

    /// <summary>
    /// Tests one HTTP Basic credential the way the Default Credential Scanner does: a success
    /// counts only when the same port refuses a request that carries no credential.
    /// </summary>
    internal Func<string, int, string, string, CancellationToken, Task<CredCheckResult>> HttpBasicProbe { get; set; }

    /// <summary>Looks up TXT or CAA records of a name on this computer's resolvers.</summary>
    internal Func<string, ushort, CancellationToken, Task<DnsLookupResult>> DnsProbe { get; set; } =
        (name, type, ct) => DnsRecordLookup.QueryAsync(
            name, type, DnsRecordLookup.SystemResolvers(), TimeSpan.FromMilliseconds(DnsTimeoutMs), ct);

    /// <summary>Reads the TLS certificate an endpoint presents; null when it presents none or cannot be reached.</summary>
    internal Func<string, int, CancellationToken, Task<CertificateInfo?>> CertificateProbe { get; set; } =
        CartographyEngine.InspectCertificateAsync;

    /// <summary>Reads an SSH server's advertised algorithms (its <c>SSH_MSG_KEXINIT</c>); null when unread.</summary>
    internal Func<string, int, CancellationToken, Task<SshKexInitSnapshot?>> SshAlgorithmsProbe { get; set; } =
        ReadSshAlgorithmsAsync;

    /// <summary>Reads the size in bits of an SSH server's RSA host key; null when unread.</summary>
    internal Func<string, int, CancellationToken, Task<int?>> SshRsaKeyBitsProbe { get; set; } =
        ReadRsaHostKeyBitsAsync;

    internal Func<string, int, CancellationToken, Task<SmbNegotiateInfo?>> SmbProbe { get; set; } =
        async (host, timeoutMs, ct) =>
        {
            var (_, smb) = await NtlmProbe.ProbeWithSmbInfoAsync(host, timeoutMs, ct).ConfigureAwait(false);
            return smb;
        };

    /// <summary>
    /// The TLS endpoints the protocol check handshook on, with whether they speak TLS 1.3 but not TLS 1.2.
    /// The cipher check offers TLS 1.2, so it reads this to tell a TLS 1.3-only server from an unreadable
    /// one, and an endpoint that closes on a weak-only offer from one that does not speak TLS.
    /// </summary>
    private readonly Dictionary<(string Ip, int Port), bool> _tlsHandshakes = [];

    // ── Constants ────────────────────────────────────────────────────

    private const int DefaultTimeoutMs = 5_000;
    private const int SshTimeoutMs = 8_000;
    private const int SnmpTimeoutMs = 2_000;

    /// <summary>The HTTP Basic credential ACC-01 tries on each web port.</summary>
    private const string DefaultHttpUser = "admin";

    /// <summary>The password of <see cref="DefaultHttpUser"/>.</summary>
    private const string DefaultHttpPassword = "admin";

    /// <summary>The smallest RSA host key ANSSI accepts for SSH (recommendations for OpenSSH).</summary>
    internal const int MinRsaHostKeyBits = 2048;

    /// <summary>The start of an SSH identification banner (RFC 4253, section 4.2).</summary>
    private const string SshBannerPrefix = "SSH-";
    private const int DnsTimeoutMs = 10_000;
    private const int MaxConcurrency = 20;

    /// <summary>The start of every HTTP status line.</summary>
    private const string HttpStatusLinePrefix = "HTTP/";

    /// <summary>Signature algorithm tokens flagged as weak on TLS certificates.</summary>
    private const string WeakSignatureSha1Token = "SHA1";
    private const string WeakSignatureMd5Token = "MD5";

    /// <summary>Ports considered standard/expected in a secure enterprise environment.</summary>
    private static readonly HashSet<int> StandardPorts =
        [DefaultPorts.Ssh, DefaultPorts.HttpStd, DefaultPorts.HttpsStd, DefaultPorts.Rdp];

    /// <summary>Ports that typically serve TLS-encrypted traffic.</summary>
    private static readonly HashSet<int> TlsPorts = [443, 8443, 636, 993, 995, 465, 990, 3269, 9443];

    /// <summary>Ports that typically serve HTTP/HTTPS traffic.</summary>
    private static readonly HashSet<int> HttpPorts = [80, 443, 8080, 8443, 9443];

    /// <summary>Well-known SNMP community strings to test.</summary>
    private static readonly string[] DefaultSnmpCommunities = ["public", "private", "community"];

    /// <summary>Default SSH credential pairs to test.</summary>
    private static readonly (string User, string Pass)[] DefaultSshCredentials =
    [
        ("root", "root"),
        ("admin", "admin"),
        ("admin", "password"),
        ("root", "toor"),
        ("pi", "raspberry"),
    ];

    /// <summary>HTTP security headers required by SecNumCloud hardening guidelines.</summary>
    private static readonly string[] RequiredSecurityHeaders =
    [
        HstsHeader,
        "Content-Security-Policy",
        "X-Frame-Options",
        "X-Content-Type-Options",
    ];

    /// <summary>The header a server must not send over plain HTTP (RFC 6797 section 7.2).</summary>
    private const string HstsHeader = "Strict-Transport-Security";

    private const string RedirectHeader = "Location";
    private const string HttpsUrlPrefix = "https://";

    // ── TLS protocol definitions (requires obsolete enum values) ─────

#pragma warning disable CA5397, CS0618, SYSLIB0039 // Obsolete TLS/SSL versions - needed to detect insecure configs
    private static readonly (string Name, SslProtocols Protocol, bool IsWeak)[] TlsProtocols =
    [
        ("SSL 3.0",  SslProtocols.Ssl3,  true),
        ("TLS 1.0",  SslProtocols.Tls,   true),
        ("TLS 1.1",  SslProtocols.Tls11, true),
        ("TLS 1.2",  SslProtocols.Tls12, false),
        ("TLS 1.3",  SslProtocols.Tls13, false),
    ];
#pragma warning restore CA5397, CS0618, SYSLIB0039

    /// <summary>Pre-compiled regex to extract CN from certificate subject.</summary>
    private static readonly Regex CnRegex = new(@"CN=([^,]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // ── Weak cipher suite names (substring matching against negotiated cipher) ──

    private static readonly string[] WeakCipherPatterns =
    [
        "RC4", "3DES", "DES_CBC", "NULL", "EXPORT", "anon",
    ];

    // ── Embedded CVE database (simplified; matches banner versions) ──

    private sealed record CveEntry(
        string Id,
        double CvssScore,
        string Severity,
        string Summary,
        string AffectedVersions,
        Func<string, bool> IsAffected);

    private static readonly Dictionary<string, List<CveEntry>> CveDatabase =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["OpenSSH"] =
        [
            new("CVE-2024-6387", 8.1, "High",
                "regreSSHion: Race condition in signal handler allows unauthenticated RCE",
                "8.5p1 - 9.7p1", v => VersionInRange(v, "8.5", "9.7")),
            new("CVE-2023-38408", 9.8, "Critical",
                "PKCS#11 provider: RCE via forwarded ssh-agent",
                "< 9.3p2", v => VersionBelow(v, "9.3.2")),
            new("CVE-2023-48795", 5.9, "Medium",
                "Terrapin: Prefix truncation attack on SSH BPP (strict kex bypass)",
                "< 9.6", v => VersionBelow(v, "9.6")),
        ],
            ["Apache"] =
        [
            new("CVE-2021-41773", 7.5, "High",
                "Path traversal and file disclosure in Apache HTTP Server 2.4.49",
                "2.4.49", v => VersionEquals(v, "2.4.49")),
            new("CVE-2023-25690", 9.8, "Critical",
                "HTTP request smuggling via mod_proxy with RewriteRule",
                "< 2.4.56", v => VersionBelow(v, "2.4.56")),
        ],
            ["nginx"] =
        [
            new("CVE-2021-23017", 7.7, "High",
                "DNS resolver off-by-one heap write allows RCE",
                "0.6.18 - 1.20.0", v => VersionInRange(v, "0.6.18", "1.20.0")),
            new("CVE-2022-41741", 7.8, "High",
                "Memory corruption via crafted mp4 file (ngx_http_mp4_module)",
                "< 1.23.2", v => VersionBelow(v, "1.23.2")),
        ],
            ["MySQL"] =
        [
            new("CVE-2023-21980", 7.1, "High",
                "Client: buffer overflow in C API",
                "< 8.0.33", v => VersionBelow(v, "8.0.33")),
        ],
            ["PostgreSQL"] =
        [
            new("CVE-2024-10979", 8.8, "High",
                "Arbitrary code execution via environment variable manipulation in PL/Perl",
                "< 17.1 / < 16.5 / < 15.9", v => VersionBelow(v, "17.1")),
            new("CVE-2023-5869", 8.8, "High",
                "Buffer overflow in integer overflow in array modification",
                "< 16.1", v => VersionBelow(v, "16.1")),
        ],
            ["Microsoft IIS"] =
        [
            new("CVE-2022-21907", 9.8, "Critical",
                "HTTP Protocol Stack (http.sys) RCE in trailer support",
                "IIS 10.0 (Win Server 2022)", v => v.StartsWith("10.", StringComparison.Ordinal) || v == "10"),
        ],
        };

    /// <summary>Banner regex patterns mapping raw banners to product names.</summary>
    private static readonly (Regex Pattern, string Software)[] BannerPatterns =
    [
        (new(@"OpenSSH[_/ ]?(\d[\d.p]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "OpenSSH"),
        (new(@"Apache(?:/| HTTPD |httpd[ /])(\d[\d.]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Apache"),
        (new(@"nginx/(\d[\d.]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "nginx"),
        (new(@"Microsoft-IIS/(\d[\d.]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Microsoft IIS"),
        (new(@"MySQL(?:.*?)?(\d[\d.]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "MySQL"),
        (new(@"PostgreSQL[/ ](\d[\d.]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "PostgreSQL"),
    ];

    // ═══════════════════════════════════════════════════════════════════
    //  Main entry point
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Runs the full SecNumCloud audit and returns the completed report.
    /// Each chapter and check is independent - a single failure never aborts
    /// the entire audit.
    /// </summary>
    public async Task<AuditReport> RunAuditAsync(
        AuditScope scope,
        AuditOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(options);
        if ((scope.Targets is null || scope.Targets.Count == 0) && string.IsNullOrWhiteSpace(scope.Subnet))
            throw new ArgumentException("Audit scope must have at least one target or a subnet.", nameof(scope));

        var report = new AuditReport { StartTime = DateTime.UtcNow, Scope = scope };

        // Phase 1: Discovery
        StatusChanged?.Invoke(_l("AuditPhaseDiscovery"));
        var (hosts, snapshot) = await DiscoverHostsAsync(scope, options.Depth, ct)
            .ConfigureAwait(false);
        report.NetworkSnapshot = snapshot;

        // A target that did not answer has no services: the chapters that read services get the reached hosts only.
        var reachedHosts = hosts.Where(h => h.IsAlive).ToList();

        // A subnet address that never answered is known by its name only: it is no host for any
        // chapter. A listed target stays, so that it is reported as not tested.
        var listedHosts = snapshot is null ? hosts : reachedHosts;

        // Phase 2: Network Security
        if (options.CheckNetwork)
        {
            StatusChanged?.Invoke(_l("AuditPhaseNetwork"));
            var chapter = BuildNetworkChapter();
            await RunNetworkChecksAsync(chapter, hosts, snapshot, ct).ConfigureAwait(false);
            report.Chapters.Add(chapter);
        }

        // Phase 3: Cryptography
        if (options.CheckCrypto)
        {
            StatusChanged?.Invoke(_l("AuditPhaseCrypto"));
            var chapter = BuildCryptoChapter();
            await RunCryptoChecksAsync(chapter, reachedHosts, snapshot, ct).ConfigureAwait(false);
            report.Chapters.Add(chapter);
        }

        // Phase 4: Access Control
        if (options.CheckAccess)
        {
            StatusChanged?.Invoke(_l("AuditPhaseAccess"));
            var chapter = BuildAccessChapter();
            await RunAccessChecksAsync(chapter, reachedHosts, listedHosts, snapshot, ct).ConfigureAwait(false);
            report.Chapters.Add(chapter);
        }

        // Phase 5: Operations Security
        if (options.CheckOperations)
        {
            StatusChanged?.Invoke(_l("AuditPhaseOperations"));
            var chapter = BuildOperationsChapter();
            await RunOperationsChecksAsync(chapter, reachedHosts, scope, snapshot, ct).ConfigureAwait(false);
            report.Chapters.Add(chapter);
        }

        report.EndTime = DateTime.UtcNow;
        StatusChanged?.Invoke(_l("AuditPhaseComplete"));
        return report;
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Phase 1: Discovery
    // ═══════════════════════════════════════════════════════════════════

    private async Task<(List<HostScanResult> Hosts, NetworkScanSnapshot? Snapshot)> DiscoverHostsAsync(
        AuditScope scope, AuditDepth depth, CancellationToken ct)
    {
        // If a subnet is provided, use the CartographyEngine for full discovery
        if (!string.IsNullOrWhiteSpace(scope.Subnet))
        {
            var scanDepth = depth switch
            {
                AuditDepth.Quick => ScanDepth.Quick,
                AuditDepth.Deep => ScanDepth.Deep,
                _ => ScanDepth.Standard,
            };

            var profile = new ScanProfile(
                Subnet: scope.Subnet,
                Depth: scanDepth,
                CustomPorts: null,
                MaxConcurrency: MaxConcurrency,
                TimeoutMs: DefaultTimeoutMs,
                SkipPing: false,
                ReverseDns: true);

            var engine = new CartographyEngine();
            engine.HostDiscoveryProgress += (done, total) =>
                PhaseProgress?.Invoke(_l("AuditPhaseNameDiscovery"), done, total);
            engine.HostCompleted += host =>
                PhaseProgress?.Invoke(_l("AuditPhaseNameScanning"), 0, 0);

            var snapshot = await engine.ScanAsync(profile, ct: ct).ConfigureAwait(false);
            return (snapshot.Hosts, snapshot);
        }

        // Otherwise probe each target individually with standard ports
        var hosts = new List<HostScanResult>();
        var hostsLock = new object();
        var targets = scope.Targets;
        var completed = 0;

        await Parallel.ForEachAsync(
            targets,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = ct },
            async (target, token) =>
            {
                var services = await ProbeHostPortsAsync(target, token).ConfigureAwait(false);
                await AttachCertificatesAsync(target, services, token).ConfigureAwait(false);
                var host = new HostScanResult(
                    IpAddress: target,
                    Hostname: null,
                    IsAlive: services.Count > 0,
                    PingLatencyMs: 0,
                    Services: services,
                    PrimaryRole: null,
                    AllRoles: []);

                lock (hostsLock)
                {
                    hosts.Add(host);
                }

                var count = Interlocked.Increment(ref completed);
                PhaseProgress?.Invoke(_l("AuditPhaseNameDiscovery"), count, targets.Count);
            }).ConfigureAwait(false);

        return (hosts, null);
    }

    /// <summary>
    /// Reads the certificate of each open TLS port that has none yet, so the certificate and domain
    /// checks have data when the scope is a host list. A port that presents no certificate, or whose
    /// probe fails, is left unchanged; cancellation requested by the caller propagates.
    /// </summary>
    internal async Task AttachCertificatesAsync(
        string host, List<ServiceResult> services, CancellationToken ct)
    {
        for (var i = 0; i < services.Count; i++)
        {
            var service = services[i];
            if (!service.IsOpen || service.Certificate is not null || !TlsPorts.Contains(service.Port))
                continue;

            try
            {
                var cert = await CertificateProbe(host, service.Port, ct).ConfigureAwait(false);
                if (cert is not null)
                    services[i] = service with { Certificate = cert };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // An unreadable certificate leaves the service as probed; nothing is logged because
                // the exception text and the host name must not reach the log.
            }
        }
    }

    /// <summary>
    /// Probes a single host against common ports when no subnet scan is used.
    /// </summary>
    private static async Task<List<ServiceResult>> ProbeHostPortsAsync(
        string host, CancellationToken ct)
    {
        var services = new List<ServiceResult>();
        var servicesLock = new object();
        var ports = CartographyEngine.StandardPorts;

        await Parallel.ForEachAsync(
            ports,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = ct },
            async (port, token) =>
            {
                try
                {
                    using var tcp = new TcpClient();
                    using var cts = new CancellationTokenSource(DefaultTimeoutMs);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cts.Token);
                    await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);

                    // Grab banner (best effort)
                    string? banner = null;
                    try
                    {
                        tcp.ReceiveTimeout = 2_000;
                        var buf = new byte[512];
                        var stream = tcp.GetStream();
                        stream.ReadTimeout = 2_000;
                        var read = await stream.ReadAsync(buf.AsMemory(), linked.Token)
                            .ConfigureAwait(false);
                        if (read > 0)
                            banner = Encoding.ASCII.GetString(buf, 0, read).Trim();
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { /* per-port timeout during banner grab */ }
                    catch (OperationCanceledException) { throw; }
                    catch { /* banner grab is best-effort */ }

                    var result = new ServiceResult(
                        Port: port,
                        IsOpen: true,
                        ServiceName: GuessServiceName(port),
                        Banner: banner,
                        Version: null,
                        ResponseTimeMs: 0);

                    lock (servicesLock)
                    {
                        services.Add(result);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    // Per-port timeout - not a scan cancellation. Skip this port.
                }
                catch (OperationCanceledException) { throw; }
                catch { /* port closed or unreachable */ }
            }).ConfigureAwait(false);

        return services;
    }

    private static string? GuessServiceName(int port) => port switch
    {
        21 => "ftp",
        22 => "ssh",
        23 => "telnet",
        25 => "smtp",
        53 => "dns",
        80 => "http",
        110 => "pop3",
        143 => "imap",
        161 => "snmp",
        443 => "https",
        445 => "smb",
        993 => "imaps",
        995 => "pop3s",
        1433 => "mssql",
        3306 => "mysql",
        DefaultPorts.Rdp => "rdp",
        5432 => "postgresql",
        DefaultPorts.Vnc => "vnc",
        8080 => "http-proxy",
        8443 => "https-alt",
        _ => null,
    };

    // ═══════════════════════════════════════════════════════════════════
    //  Phase 2: Network Security (Chapter NET - 4 checks)
    // ═══════════════════════════════════════════════════════════════════

    internal AuditChapter BuildNetworkChapter() => new("NET", () => _l("AuditChapterNetwork"), "SecNumCloud 3.2 - 9.1 Network Architecture")
    {
        Checks =
        [
            new("NET-01", () => _l("AuditCheckNet01Name"), "9.1.2"),
            new("NET-02", () => _l("AuditCheckNet02Name"), "9.1.3"),
            new("NET-03", () => _l("AuditCheckNet03Name"), "9.1.4"),
            new("NET-04", () => _l("AuditCheckNet04Name"), "9.1.1"),
        ],
    };

    internal async Task RunNetworkChecksAsync(
        AuditChapter chapter,
        List<HostScanResult> hosts,
        NetworkScanSnapshot? snapshot,
        CancellationToken ct)
    {
        var completed = 0;
        var total = chapter.Checks.Count;

        // A target that did not answer has no services: it is reported as not tested, never counted as clean.
        var reachedHosts = hosts.Where(h => h.IsAlive).ToList();
        // In a subnet these addresses are left out and counted; in a target list they were asked for.
        var silentHosts = hosts.Where(h => !h.IsAlive).ToList();
        List<HostScanResult> unreachedHosts = snapshot is null ? silentHosts : [];
        var nameOnlyCount = snapshot is null ? 0 : silentHosts.Count;
        var onlyRefusals = snapshot is not null
            && reachedHosts.Count > 0
            && reachedHosts.All(h => h.AnsweredByRefusalOnly);
        string NoHostSummary() => NoReachedHostSummary(snapshot);
        string WithSubnetNotes(string summary)
        {
            if (nameOnlyCount > 0)
            {
                summary += " " + _countLocalizer.FormatCount(
                    nameOnlyCount, "AuditCheckNet01NameOnlyOne", "AuditCheckNet01NameOnly", nameOnlyCount);
            }

            return onlyRefusals ? summary + " " + _l("AuditCheckNet01OnlyRefusals") : summary;
        }

        // NET-01: Open ports inventory
        var net01 = chapter.Checks[0];
        try
        {
            var totalOpen = 0;
            foreach (var host in unreachedHosts)
            {
                net01.Evidence.Add(new AuditEvidence(
                    host.IpAddress,
                    () => _l("AuditEvidenceHostNotReached")));
            }

            foreach (var host in reachedHosts)
            {
                var openPorts = host.Services.Where(s => s.IsOpen).ToList();
                totalOpen += openPorts.Count;
                if (openPorts.Count > 0)
                {
                    net01.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => _countLocalizer.FormatCount(
                            openPorts.Count,
                            "AuditEvidenceOpenPortsOne",
                            "AuditEvidenceOpenPorts",
                            openPorts.Count,
                            string.Join(", ", openPorts.Select(p => $"{p.Port}/{p.ServiceName ?? _l("AuditServiceUnknown")}")))));
                }
            }
            string OpenPortsText() =>
                _countLocalizer.FormatCount(totalOpen, "AuditCountOpenPortsOne", "AuditCountOpenPorts", totalOpen);
            if (reachedHosts.Count == 0)
            {
                net01.Status = AuditStatus.Skipped;
                net01.SetSummary(() => WithSubnetNotes(NoHostSummary()));
            }
            else if (unreachedHosts.Count > 0)
            {
                net01.Status = AuditStatus.Warning;
                net01.SetSummary(() => _countLocalizer.FormatCount(
                    unreachedHosts.Count,
                    "AuditCheckNet01SummaryPartlyOne",
                    "AuditCheckNet01SummaryPartly",
                    OpenPortsText(),
                    CountHosts(reachedHosts.Count),
                    unreachedHosts.Count));
            }
            else
            {
                net01.Status = AuditStatus.Pass;
                net01.SetSummary(() => WithSubnetNotes(
                    string.Format(_l("AuditCheckNet01Summary"), OpenPortsText(), CountHosts(reachedHosts.Count))));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            net01.Status = AuditStatus.Error;
            string error = ex.Message;
            net01.SetSummary(() => string.Format(_l("AuditCheckNet01Error"), error));
        }
        CheckCompleted?.Invoke(net01);
        PhaseProgress?.Invoke(_l("AuditPhaseNameNetwork"), ++completed, total);

        // NET-02: Unnecessary services
        var net02 = chapter.Checks[1];
        try
        {
            var flaggedCount = 0;
            foreach (var host in reachedHosts)
            {
                var nonStandard = host.Services
                    .Where(s => s.IsOpen && !StandardPorts.Contains(s.Port))
                    .ToList();

                if (nonStandard.Count > 0)
                {
                    flaggedCount += nonStandard.Count;
                    net02.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => _countLocalizer.FormatCount(
                            nonStandard.Count,
                            "AuditEvidenceNonStdPortOne",
                            "AuditEvidenceNonStdPort",
                            string.Join(", ", nonStandard.Select(p =>
                                $"{p.Port}/{p.ServiceName ?? _l("AuditServiceUnknown")}")))));
                }
            }

            if (reachedHosts.Count == 0)
            {
                net02.Status = AuditStatus.Skipped;
                net02.SetSummary(() => NoHostSummary());
            }
            else if (flaggedCount == 0)
            {
                net02.Status = AuditStatus.Pass;
                net02.SetSummary(() => _l("AuditCheckNet02SummaryPass"));
            }
            else
            {
                net02.Status = AuditStatus.Warning;
                net02.SetSummary(() => _countLocalizer.FormatCount(flaggedCount, "AuditCheckNet02SummaryWarnOne", "AuditCheckNet02SummaryWarn", flaggedCount));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            net02.Status = AuditStatus.Error;
            string error = ex.Message;
            net02.SetSummary(() => string.Format(_l("AuditCheckNet02Error"), error));
        }
        CheckCompleted?.Invoke(net02);
        PhaseProgress?.Invoke(_l("AuditPhaseNameNetwork"), ++completed, total);

        // NET-03: HTTP security headers
        var net03 = chapter.Checks[2];
        try
        {
            await CheckHttpSecurityHeadersAsync(net03, reachedHosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            net03.Status = AuditStatus.Error;
            string error = ex.Message;
            net03.SetSummary(() => string.Format(_l("AuditCheckNet03Error"), error));
        }
        CheckCompleted?.Invoke(net03);
        PhaseProgress?.Invoke(_l("AuditPhaseNameNetwork"), ++completed, total);

        // NET-04: Network segmentation (informational)
        var net04 = chapter.Checks[3];
        try
        {
            var subnets = new HashSet<string>();
            foreach (var host in reachedHosts)
            {
                var parts = host.IpAddress.Split('.');
                if (parts.Length == 4)
                    subnets.Add($"{parts[0]}.{parts[1]}.{parts[2]}.0/24");
            }

            if (snapshot?.DetectedVlans is { Count: > 0 } vlans)
            {
                foreach (var vlan in vlans)
                {
                    net04.Evidence.Add(new AuditEvidence(
                        vlan.Subnet,
                        () => _countLocalizer.FormatCount(
                            vlan.MemberIps.Count,
                            "AuditEvidenceVlanOne",
                            "AuditEvidenceVlan",
                            vlan.VlanId?.ToString() ?? "N/A",
                            vlan.Name,
                            vlan.MemberIps.Count)));
                }
            }

            net04.Status = reachedHosts.Count == 0
                ? AuditStatus.Skipped
                : subnets.Count > 1 ? AuditStatus.Pass : AuditStatus.Warning;
            net04.SetSummary(() => reachedHosts.Count == 0
                ? NoHostSummary()
                : snapshot?.DetectedVlans is { Count: > 0 }
                ? string.Format(
                    _l("AuditCheckNet04SummaryVlan"),
                    _countLocalizer.FormatCount(subnets.Count, "AuditCountSubnetsOne", "AuditCountSubnets", subnets.Count),
                    _countLocalizer.FormatCount(
                        snapshot.DetectedVlans.Count,
                        "AuditCountVlansOne",
                        "AuditCountVlans",
                        snapshot.DetectedVlans.Count))
                : _countLocalizer.FormatCount(subnets.Count, "AuditCheckNet04SummaryNoVlanOne", "AuditCheckNet04SummaryNoVlan", subnets.Count));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            net04.Status = AuditStatus.Error;
            string error = ex.Message;
            net04.SetSummary(() => string.Format(_l("AuditCheckNet04Error"), error));
        }
        CheckCompleted?.Invoke(net04);
        PhaseProgress?.Invoke(_l("AuditPhaseNameNetwork"), ++completed, total);
    }

    /// <summary>
    /// The text of a check that found no reached host to read. A subnet scan carries a snapshot and a
    /// target list does not, so the snapshot tells which of the two wordings is true.
    /// </summary>
    private string NoReachedHostSummary(NetworkScanSnapshot? snapshot) =>
        _l(snapshot is null ? "AuditSummaryNoTargetReached" : "AuditSummaryNoHostFound");

    /// <summary>
    /// Sets the verdict of a check that has endpoints it could not read: none read at all is skipped,
    /// some read with no finding is a warning. Returns false when the check keeps its ordinary verdict.
    /// </summary>
    private bool TryApplyUnreadVerdict(AuditCheck check, int checkedCount, int unreadCount, int findingCount)
    {
        if (unreadCount == 0)
            return false;

        if (checkedCount == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _countLocalizer.FormatCount(
                unreadCount, "AuditSummaryNoneReadOne", "AuditSummaryNoneRead", unreadCount));
            return true;
        }

        if (findingCount > 0)
            return false;

        check.Status = AuditStatus.Warning;
        check.SetSummary(() => _countLocalizer.FormatCount(
            unreadCount, "AuditSummaryPartlyReadOne", "AuditSummaryPartlyRead", checkedCount, unreadCount));
        return true;
    }

    /// <summary>The evidence line of an endpoint that was found but could not be read from this computer.</summary>
    private AuditEvidence EndpointNotRead(string ip, int port) => new(
        ip,
        () => string.Format(_l("AuditEvidenceEndpointNotRead"), port));

    /// <summary>
    /// For each HTTP/HTTPS port across all hosts, fetch headers via raw TCP
    /// and verify the presence of required security headers.
    /// </summary>
    internal async Task CheckHttpSecurityHeadersAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var missingCount = 0;
        var checkedCount = 0;
        var unreadCount = 0;

        foreach (var host in hosts)
        {
            var webServices = host.Services
                .Where(s => s.IsOpen && HttpPorts.Contains(s.Port))
                .ToList();

            foreach (var svc in webServices)
            {
                ct.ThrowIfCancellationRequested();
                var useTls = TlsPorts.Contains(svc.Port);

                try
                {
                    var headers = await HttpHeadersProbe(
                        host.IpAddress, svc.Port, useTls, ct).ConfigureAwait(false);
                    checkedCount++;

                    // A plain port that sends the client to HTTPS is asked for nothing else.
                    if (!useTls
                        && headers.TryGetValue(RedirectHeader, out var location)
                        && location.StartsWith(HttpsUrlPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!webServices.Any(s => TlsPorts.Contains(s.Port)))
                        {
                            check.Evidence.Add(new AuditEvidence(
                                host.IpAddress,
                                () => string.Format(_l("AuditEvidenceRedirectNoHttpsPort"), svc.Port)));
                        }

                        continue;
                    }

                    var missing = RequiredSecurityHeaders
                        .Where(h => !headers.ContainsKey(h) && (useTls || h != HstsHeader))
                        .ToList();
                    if (useTls && missing.Count == 0)
                    {
                        continue;
                    }

                    // One failing service per port, whatever the number of evidence lines.
                    missingCount++;
                    var rawData = string.Join("\n", headers.Select(kv => $"{kv.Key}: {kv.Value}"));
                    if (!useTls)
                    {
                        check.Evidence.Add(new AuditEvidence(
                            host.IpAddress,
                            () => string.Format(_l("AuditEvidenceNoHttpsRedirect"), svc.Port))
                        {
                            RawData = rawData,
                        });
                    }

                    if (missing.Count > 0)
                    {
                        check.Evidence.Add(new AuditEvidence(
                            host.IpAddress,
                            () => _countLocalizer.FormatCount(
                                missing.Count,
                                "AuditEvidenceMissingHeadersOne",
                                "AuditEvidenceMissingHeaders",
                                svc.Port,
                                string.Join(", ", missing)))
                        {
                            RawData = rawData,
                        });
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch
                {
                    unreadCount++;
                    check.Evidence.Add(EndpointNotRead(host.IpAddress, svc.Port));
                }
            }
        }

        if (TryApplyUnreadVerdict(check, checkedCount, unreadCount, missingCount))
        {
            return;
        }

        if (checkedCount == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckNet03SummarySkip"));
        }
        else if (missingCount == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckNet03SummaryPassOne", "AuditCheckNet03SummaryPass", checkedCount));
        }
        else
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(missingCount, "AuditCheckNet03SummaryFailOne", "AuditCheckNet03SummaryFail", missingCount, checkedCount));
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Phase 3: Cryptography (Chapter CRY - 4 checks)
    // ═══════════════════════════════════════════════════════════════════

    private AuditChapter BuildCryptoChapter() => new("CRY", () => _l("AuditChapterCrypto"), "SecNumCloud 3.2 - 10.1 Cryptographic Controls")
    {
        Checks =
        [
            new("CRY-01", () => _l("AuditCheckCry01Name"), "10.1.1"),
            new("CRY-02", () => _l("AuditCheckCry02Name"), "10.1.2"),
            new("CRY-03", () => _l("AuditCheckCry03Name"), "10.1.3"),
            new("CRY-04", () => _l("AuditCheckCry04Name"), "10.1.4"),
        ],
    };

    private async Task RunCryptoChecksAsync(
        AuditChapter chapter,
        List<HostScanResult> hosts,
        NetworkScanSnapshot? snapshot,
        CancellationToken ct)
    {
        _tlsHandshakes.Clear();
        var completed = 0;
        var total = chapter.Checks.Count;

        // CRY-01: TLS protocol versions
        var cry01 = chapter.Checks[0];
        try
        {
            await CheckTlsProtocolVersionsAsync(cry01, hosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            cry01.Status = AuditStatus.Error;
            string error = ex.Message;
            cry01.SetSummary(() => string.Format(_l("AuditCheckCry01Error"), error));
        }
        CheckCompleted?.Invoke(cry01);
        PhaseProgress?.Invoke(_l("AuditPhaseNameCrypto"), ++completed, total);

        // CRY-02: Weak cipher suites
        var cry02 = chapter.Checks[1];
        try
        {
            await CheckWeakCiphersAsync(cry02, hosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            cry02.Status = AuditStatus.Error;
            string error = ex.Message;
            cry02.SetSummary(() => string.Format(_l("AuditCheckCry02Error"), error));
        }
        CheckCompleted?.Invoke(cry02);
        PhaseProgress?.Invoke(_l("AuditPhaseNameCrypto"), ++completed, total);

        // CRY-03: Certificate validity
        var cry03 = chapter.Checks[2];
        try
        {
            CheckCertificateValidity(cry03, hosts);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            cry03.Status = AuditStatus.Error;
            string error = ex.Message;
            cry03.SetSummary(() => string.Format(_l("AuditCheckCry03Error"), error));
        }
        CheckCompleted?.Invoke(cry03);
        PhaseProgress?.Invoke(_l("AuditPhaseNameCrypto"), ++completed, total);

        // CRY-04: SSH key strength
        var cry04 = chapter.Checks[3];
        try
        {
            await CheckSshKeyStrengthAsync(cry04, hosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            cry04.Status = AuditStatus.Error;
            string error = ex.Message;
            cry04.SetSummary(() => string.Format(_l("AuditCheckCry04Error"), error));
        }
        CheckCompleted?.Invoke(cry04);
        PhaseProgress?.Invoke(_l("AuditPhaseNameCrypto"), ++completed, total);
    }

    /// <summary>
    /// Tests each TLS port for support of deprecated protocol versions (SSL3, TLS1.0, TLS1.1).
    /// </summary>
    internal async Task CheckTlsProtocolVersionsAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var weakFound = 0;
        var checkedEndpoints = 0;
        var unreadCount = 0;

        foreach (var host in hosts)
        {
            var tlsServices = host.Services
                .Where(s => s.IsOpen && TlsPorts.Contains(s.Port))
                .ToList();

            foreach (var svc in tlsServices)
            {
                ct.ThrowIfCancellationRequested();
                var weakProtocols = new List<string>();
                var anyHandshake = false;
                var tls13Handshake = false;
                var tls12Handshake = false;

                foreach (var (name, protocol, isWeak) in TlsProtocols)
                {
                    var supported = await TlsProtocolProbe(
                        host.IpAddress, svc.Port, protocol, ct).ConfigureAwait(false);

                    if (!supported)
                        continue;

                    anyHandshake = true;
                    if (protocol == SslProtocols.Tls13)
                        tls13Handshake = true;
                    if (protocol == SslProtocols.Tls12)
                        tls12Handshake = true;
                    if (isWeak)
                        weakProtocols.Add(name);
                }

                if (!anyHandshake)
                {
                    unreadCount++;
                    check.Evidence.Add(EndpointNotRead(host.IpAddress, svc.Port));
                    continue;
                }

                checkedEndpoints++;
                _tlsHandshakes[(host.IpAddress, svc.Port)] = tls13Handshake && !tls12Handshake;

                if (weakProtocols.Count > 0)
                {
                    weakFound++;
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => _countLocalizer.FormatCount(
                            weakProtocols.Count,
                            "AuditEvidenceDeprecatedProtoOne",
                            "AuditEvidenceDeprecatedProto",
                            svc.Port,
                            string.Join(", ", weakProtocols))));
                }
            }
        }

        if (TryApplyUnreadVerdict(check, checkedEndpoints, unreadCount, weakFound))
        {
            return;
        }

        if (checkedEndpoints == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckCry01SummarySkip"));
        }
        else if (weakFound == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedEndpoints, "AuditCheckCry01SummaryPassOne", "AuditCheckCry01SummaryPass", checkedEndpoints));
        }
        else
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(weakFound, "AuditCheckCry01SummaryFailOne", "AuditCheckCry01SummaryFail", weakFound, checkedEndpoints));
        }
    }

    /// <summary>
    /// Offers each TLS port only known weak cipher suites (RC4, 3DES, DES, NULL, EXPORT, anonymous)
    /// in a hand-built ClientHello and lists those the server accepts. The offer does not go
    /// through this computer's TLS stack, which refuses to offer these suites.
    /// </summary>
    internal async Task CheckWeakCiphersAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var weakFound = 0;
        var checkedEndpoints = 0;
        var unreadCount = 0;

        foreach (var host in hosts)
        {
            var tlsServices = host.Services
                .Where(s => s.IsOpen && TlsPorts.Contains(s.Port))
                .ToList();

            foreach (var svc in tlsServices)
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    var cipherName = await CipherProbe(
                        host.IpAddress, svc.Port, ct).ConfigureAwait(false);

                    // No answer is a read failure, unless the protocol check saw this endpoint speak
                    // TLS 1.3 and refuse TLS 1.2 (nothing to flag there).
                    if (cipherName is null &&
                        !(_tlsHandshakes.TryGetValue((host.IpAddress, svc.Port), out var tls13Only) && tls13Only))
                    {
                        unreadCount++;
                        check.Evidence.Add(EndpointNotRead(host.IpAddress, svc.Port));
                        continue;
                    }

                    checkedEndpoints++;
                    if (cipherName is not null &&
                        WeakCipherPatterns.Any(p =>
                            cipherName.Contains(p, StringComparison.OrdinalIgnoreCase)))
                    {
                        weakFound++;
                        check.Evidence.Add(new AuditEvidence(
                            host.IpAddress,
                            () => string.Format(_l("AuditEvidenceWeakCipher"), svc.Port, cipherName)));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    unreadCount++;
                    check.Evidence.Add(EndpointNotRead(host.IpAddress, svc.Port));
                }
            }
        }

        if (TryApplyUnreadVerdict(check, checkedEndpoints, unreadCount, weakFound))
        {
            return;
        }

        if (checkedEndpoints == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckCry02SummarySkip"));
        }
        else if (weakFound == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedEndpoints, "AuditCheckCry02SummaryPassOne", "AuditCheckCry02SummaryPass", checkedEndpoints));
        }
        else
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(weakFound, "AuditCheckCry02SummaryFailOne", "AuditCheckCry02SummaryFail", weakFound, checkedEndpoints));
        }
    }

    /// <summary>
    /// Validates certificate expiry and signature algorithm using data
    /// from the discovery snapshot.
    /// </summary>
    internal void CheckCertificateValidity(AuditCheck check, List<HostScanResult> hosts)
    {
        var expiredCount = 0;
        var expiringSoonCount = 0;
        var weakSigCount = 0;
        var checkedCount = 0;

        foreach (var host in hosts)
        {
            foreach (var svc in host.Services.Where(s => s.Certificate is not null))
            {
                checkedCount++;
                var cert = svc.Certificate!;

                if (cert.IsExpired)
                {
                    expiredCount++;
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceCertExpired"),
                            svc.Port, cert.NotAfter.ToString("yyyy-MM-dd"), cert.Subject)));
                }
                else if (cert.ExpiresSoon)
                {
                    expiringSoonCount++;
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceCertExpiringSoon"),
                            svc.Port, cert.NotAfter.ToString("yyyy-MM-dd"), cert.Subject)));
                }

                // Check weak signature algorithms
                if (cert.SignatureAlgorithm.Contains(WeakSignatureSha1Token, StringComparison.OrdinalIgnoreCase) ||
                    cert.SignatureAlgorithm.Contains(WeakSignatureMd5Token, StringComparison.OrdinalIgnoreCase))
                {
                    weakSigCount++;
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceWeakSigAlgo"), svc.Port, cert.SignatureAlgorithm)));
                }
            }
        }

        if (checkedCount == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckCry03SummarySkip"));
        }
        else if (expiredCount > 0)
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(
                expiredCount,
                "AuditCheckCry03SummaryFailOne",
                "AuditCheckCry03SummaryFail",
                expiredCount,
                expiringSoonCount,
                checkedCount));
        }
        else if (weakSigCount > 0)
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(
                weakSigCount,
                "AuditCheckCry03SummaryWeakSigOne",
                "AuditCheckCry03SummaryWeakSig",
                weakSigCount,
                checkedCount));
        }
        else if (expiringSoonCount > 0)
        {
            check.Status = AuditStatus.Warning;
            check.SetSummary(() => _countLocalizer.FormatCount(expiringSoonCount, "AuditCheckCry03SummaryWarnOne", "AuditCheckCry03SummaryWarn", expiringSoonCount, checkedCount));
        }
        else
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckCry03SummaryPassOne", "AuditCheckCry03SummaryPass", checkedCount));
        }
    }

    /// <summary>
    /// Reads the host key algorithms each SSH server advertises in its key exchange offer and
    /// flags DSA and SHA-1 RSA signatures, then reads the size of its RSA host key, when it has
    /// one, and flags a key under <see cref="MinRsaHostKeyBits"/> bits. No credential is sent.
    /// Every port identified as SSH is checked, not only port 22.
    /// </summary>
    internal async Task CheckSshKeyStrengthAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var checkedCount = 0;
        var weakCount = 0;
        var unreadCount = 0;

        foreach (var host in hosts)
        {
            var sshServices = host.Services.Where(IsSshService).ToList();

            foreach (var svc in sshServices)
            {
                ct.ThrowIfCancellationRequested();

                var snapshot = await SshAlgorithmsProbe(host.IpAddress, svc.Port, ct).ConfigureAwait(false);
                if (snapshot is null)
                {
                    unreadCount++;
                    check.Evidence.Add(EndpointNotRead(host.IpAddress, svc.Port));
                    continue;
                }

                var weakAlgorithms = SshServerAuditEngine.Evaluate(snapshot).Algorithms
                    .Where(a => a.Category == SshAlgorithmCategory.HostKey
                        && a.Rating is SshAlgorithmRating.Weak or SshAlgorithmRating.Insecure)
                    .Select(a => a.Name)
                    .ToList();

                int? rsaBits = null;
                if (snapshot.HostKeys.Any(IsRsaHostKeyAlgorithm))
                {
                    rsaBits = await SshRsaKeyBitsProbe(host.IpAddress, svc.Port, ct).ConfigureAwait(false);
                }

                var shortRsa = rsaBits is { } bits && bits < MinRsaHostKeyBits;
                if (weakAlgorithms.Count > 0)
                {
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceWeakSshHostKeyAlgorithms"), svc.Port, string.Join(", ", weakAlgorithms)),
                        () => string.Format(_l("AuditRawBanner"), snapshot.ServerBanner)));
                }

                if (shortRsa)
                {
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceShortRsaHostKey"), svc.Port, rsaBits, MinRsaHostKeyBits)));
                }

                if (weakAlgorithms.Count > 0 || shortRsa)
                {
                    checkedCount++;
                    weakCount++;
                    continue;
                }

                // An RSA key whose size could not be read leaves this server only partly checked.
                if (snapshot.HostKeys.Any(IsRsaHostKeyAlgorithm) && rsaBits is null)
                {
                    unreadCount++;
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceRsaHostKeySizeNotRead"), svc.Port)));
                    continue;
                }

                checkedCount++;
                check.Evidence.Add(new AuditEvidence(
                    host.IpAddress,
                    () => string.Format(_l("AuditEvidenceSshHostKeyAlgorithms"), svc.Port, string.Join(", ", snapshot.HostKeys)),
                    () => string.Format(_l("AuditRawBanner"), snapshot.ServerBanner)));
            }
        }

        if (TryApplyUnreadVerdict(check, checkedCount, unreadCount, weakCount))
        {
            return;
        }

        if (checkedCount == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckCry04SummarySkip"));
        }
        else if (weakCount > 0)
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(weakCount, "AuditCheckCry04SummaryFailOne", "AuditCheckCry04SummaryFail", weakCount, checkedCount));
        }
        else
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckCry04SummaryPassOne", "AuditCheckCry04SummaryPass", checkedCount));
        }
    }

    /// <summary>An open port identified as SSH: port 22, a service named ssh, or an SSH banner.</summary>
    private static bool IsSshService(ServiceResult svc) =>
        svc.IsOpen
        && (svc.Port == DefaultPorts.Ssh
            || string.Equals(svc.ServiceName, "ssh", StringComparison.OrdinalIgnoreCase)
            || (svc.Banner?.StartsWith(SshBannerPrefix, StringComparison.Ordinal) ?? false));

    private static bool IsRsaHostKeyAlgorithm(string name) =>
        name.StartsWith("ssh-rsa", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("rsa-sha2-", StringComparison.OrdinalIgnoreCase);

    // ═══════════════════════════════════════════════════════════════════
    //  Phase 4: Access Control (Chapter ACC - 3 checks)
    // ═══════════════════════════════════════════════════════════════════

    private AuditChapter BuildAccessChapter() => new("ACC", () => _l("AuditChapterAccess"), "SecNumCloud 3.2 - 9.2 Access Management")
    {
        Checks =
        [
            new("ACC-01", () => _l("AuditCheckAcc01Name"), "9.2.3"),
            new("ACC-02", () => _l("AuditCheckAcc02Name"), "9.2.4"),
            new("ACC-03", () => _l("AuditCheckAcc03Name"), "9.2.5"),
        ],
    };

    private async Task RunAccessChecksAsync(
        AuditChapter chapter,
        List<HostScanResult> hosts,
        List<HostScanResult> listedHosts,
        NetworkScanSnapshot? snapshot,
        CancellationToken ct)
    {
        var completed = 0;
        var total = chapter.Checks.Count;

        // ACC-01: Default credentials
        var acc01 = chapter.Checks[0];
        try
        {
            await CheckDefaultCredentialsAsync(acc01, hosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            acc01.Status = AuditStatus.Error;
            string error = ex.Message;
            acc01.SetSummary(() => string.Format(_l("AuditCheckAcc01Error"), error));
        }
        CheckCompleted?.Invoke(acc01);
        PhaseProgress?.Invoke(_l("AuditPhaseNameAccess"), ++completed, total);

        // ACC-02: SMB signing
        var acc02 = chapter.Checks[1];
        try
        {
            await CheckSmbSigningAsync(acc02, hosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            acc02.Status = AuditStatus.Error;
            string error = ex.Message;
            acc02.SetSummary(() => string.Format(_l("AuditCheckAcc02Error"), error));
        }
        CheckCompleted?.Invoke(acc02);
        PhaseProgress?.Invoke(_l("AuditPhaseNameAccess"), ++completed, total);

        // ACC-03: SNMP community strings
        var acc03 = chapter.Checks[2];
        try
        {
            // Every listed target: an SNMP-only device has no open TCP port and counts as not reached.
            await CheckSnmpCommunityAsync(acc03, listedHosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            acc03.Status = AuditStatus.Error;
            string error = ex.Message;
            acc03.SetSummary(() => string.Format(_l("AuditCheckAcc03Error"), error));
        }
        CheckCompleted?.Invoke(acc03);
        PhaseProgress?.Invoke(_l("AuditPhaseNameAccess"), ++completed, total);
    }

    /// <summary>
    /// Tests SSH services for common default username/password combinations
    /// and SNMP for default community strings.
    /// </summary>
    private async Task CheckDefaultCredentialsAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var vulnerableCount = 0;
        var checkedCount = 0;
        var notTestedCount = 0;
        var noAuthenticationCount = 0;

        foreach (var host in hosts)
        {
            // SSH default credential check
            var sshServices = host.Services.Where(s => s.IsOpen && s.Port == 22).ToList();
            foreach (var svc in sshServices)
            {
                ct.ThrowIfCancellationRequested();
                checkedCount++;
                CredCheckResult? notTested = null;
                var verdictReached = false;

                foreach (var (user, pass) in DefaultSshCredentials)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = await TestSshCredentialAsync(
                        host.IpAddress, svc.Port, user, pass, ct).ConfigureAwait(false);

                    // The key was refused during key exchange: no credential reached this host, so
                    // it is neither a weak nor a strong credential result, and it is not counted
                    // as checked.
                    if (_hostKeyPins.TryGetRefusal(host.IpAddress, svc.Port) is { } refusal)
                    {
                        checkedCount--;
                        check.Evidence.Add(new AuditEvidence(
                            host.IpAddress,
                            () => string.Format(
                                _l("AuditEvidenceSshHostKeyRefused"), svc.Port, refusal.Algorithm, refusal.Fingerprint)));
                        verdictReached = true;
                        break;
                    }

                    if (result.Outcome == CredCheckOutcome.Accepted)
                    {
                        vulnerableCount++;
                        verdictReached = true;
                        check.Evidence.Add(new AuditEvidence(
                            host.IpAddress,
                            () => string.Format(_l("AuditEvidenceSshDefaultCred"), svc.Port, user)));
                        break; // One match is enough per host
                    }

                    if (result.Outcome == CredCheckOutcome.NotTested)
                    {
                        notTested ??= result;

                        // A failure before any credential was sent would repeat for every other pair.
                        if (result.StopsPort)
                        {
                            break;
                        }
                    }
                }

                // A service whose credentials could not be tested is not a service that was checked.
                if (!verdictReached && notTested is { } sshNotTested)
                {
                    checkedCount--;
                    notTestedCount++;
                    check.Evidence.Add(NotTestedEvidence(host.IpAddress, svc.Port, sshNotTested));
                }

                // The key the audit pinned for this host, so the report names what was tested.
                if (_hostKeyPins.TryGetRefusal(host.IpAddress, svc.Port) is null
                    && _hostKeyPins.Recorded(host.IpAddress, svc.Port) is { } pinned)
                {
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceSshHostKey"), svc.Port, pinned.Algorithm, pinned.Fingerprint)));
                }
            }

            // HTTP Basic Auth check on web services
            var webServices = host.Services
                .Where(s => s.IsOpen && HttpPorts.Contains(s.Port))
                .ToList();

            foreach (var svc in webServices)
            {
                ct.ThrowIfCancellationRequested();
                checkedCount++;

                var httpResult = await HttpBasicProbe(
                    host.IpAddress, svc.Port, DefaultHttpUser, DefaultHttpPassword, ct)
                    .ConfigureAwait(false);

                if (httpResult is { Outcome: CredCheckOutcome.NotTested, Reason: CredCheckNotTestedReason.NoAuthenticationRequired })
                {
                    // A page that asks for no credential has no default credential: the service is
                    // named, but it is neither checked nor counted as not tested.
                    checkedCount--;
                    noAuthenticationCount++;
                    check.Evidence.Add(NotTestedEvidence(host.IpAddress, svc.Port, httpResult));
                }
                else if (httpResult.Outcome == CredCheckOutcome.Accepted)
                {
                    vulnerableCount++;
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceHttpDefaultCred"), svc.Port)));
                }
                else if (httpResult.Outcome == CredCheckOutcome.NotTested)
                {
                    checkedCount--;
                    notTestedCount++;
                    check.Evidence.Add(NotTestedEvidence(host.IpAddress, svc.Port, httpResult));
                }
            }
        }

        // A host whose key did not match the trust store was not tested: that must stand out, so it
        // is never folded into Skipped or Pass.
        int hostKeyRefusals = _hostKeyPins.Refusals.Count;
        string HostKeyNote() => hostKeyRefusals > 0
            ? " " + _countLocalizer.FormatCount(hostKeyRefusals, "AuditCheckAcc01SummaryHostKeyMismatchOne", "AuditCheckAcc01SummaryHostKeyMismatch", hostKeyRefusals)
            : string.Empty;

        // A service that was not reached is not a service that passed: it is named beside the key refusals.
        string NotTestedNote() => notTestedCount > 0
            ? " " + _countLocalizer.FormatCount(notTestedCount, "AuditCheckAcc01SummaryNotTestedOne", "AuditCheckAcc01SummaryNotTested", notTestedCount)
            : string.Empty;

        if (hostKeyRefusals > 0 && vulnerableCount == 0)
        {
            check.Status = AuditStatus.Warning;
            check.SetSummary(() => (HostKeyNote() + NotTestedNote()).Trim());
            return;
        }

        if (vulnerableCount > 0)
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(vulnerableCount, "AuditCheckAcc01SummaryFailOne", "AuditCheckAcc01SummaryFail", vulnerableCount) + HostKeyNote() + NotTestedNote());
        }
        else if (notTestedCount > 0)
        {
            check.Status = AuditStatus.Warning;
            check.SetSummary(() => NotTestedNote().Trim());
        }
        else if (checkedCount == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => noAuthenticationCount > 0
                ? _countLocalizer.FormatCount(
                    noAuthenticationCount,
                    "AuditCheckAcc01SummaryNoAuthenticationOne",
                    "AuditCheckAcc01SummaryNoAuthentication",
                    noAuthenticationCount)
                : _l("AuditCheckAcc01SummarySkip"));
        }
        else
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckAcc01SummaryPassOne", "AuditCheckAcc01SummaryPass", checkedCount));
        }
    }

    /// <summary>
    /// Probes SMB on port 445 via NtlmProbe to check whether signing is required.
    /// </summary>
    internal async Task CheckSmbSigningAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var notRequiredCount = 0;
        var checkedCount = 0;
        var unreadCount = 0;

        foreach (var host in hosts)
        {
            var smbServices = host.Services.Where(s => s.IsOpen && s.Port == 445).ToList();
            foreach (var svc in smbServices)
            {
                ct.ThrowIfCancellationRequested();

                // Prefer SmbInfo from snapshot if available
                var smbInfo = host.SmbInfo;

                if (smbInfo is null)
                {
                    // Probe directly if not in snapshot
                    smbInfo = await SmbProbe(host.IpAddress, DefaultTimeoutMs, ct).ConfigureAwait(false);
                }

                if (smbInfo is null)
                {
                    unreadCount++;
                    check.Evidence.Add(EndpointNotRead(host.IpAddress, svc.Port));
                    continue;
                }

                checkedCount++;

                if (!smbInfo.SigningRequired)
                {
                    notRequiredCount++;
                    check.Evidence.Add(new AuditEvidence(
                        host.IpAddress,
                        () => string.Format(_l("AuditEvidenceSmbNoSigning"),
                            smbInfo.DialectRevision, smbInfo.SigningEnabled)));
                }
            }
        }

        if (TryApplyUnreadVerdict(check, checkedCount, unreadCount, notRequiredCount))
        {
            return;
        }

        if (checkedCount == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckAcc02SummarySkip"));
        }
        else if (notRequiredCount == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckAcc02SummaryPassOne", "AuditCheckAcc02SummaryPass", checkedCount));
        }
        else
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(notRequiredCount, "AuditCheckAcc02SummaryFailOne", "AuditCheckAcc02SummaryFail", notRequiredCount, checkedCount));
        }
    }

    /// <summary>
    /// Sends the default communities to one target by UDP. Answered is false when no datagram came
    /// back, a target whose name does not resolve included: nothing was tested there.
    /// </summary>
    private static async Task<(bool Answered, List<string> Accepted)> QueryDefaultCommunitiesAsync(
        string target, CancellationToken ct)
    {
        if (!IPAddress.TryParse(target, out var address))
        {
            try
            {
                var resolved = await Dns.GetHostAddressesAsync(target, ct).ConfigureAwait(false);
                address = resolved.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? resolved.FirstOrDefault();
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
                address = null;
            }
        }

        if (address is null)
        {
            return (false, []);
        }

        // A socket error of one target (no route, for one) must not end the check for all of them.
        async Task<CredCheckResult?> QueryAsync(string community)
        {
            try
            {
                return await UdpProbeEngine
                    .QuerySnmpCommunityAsync(address, DefaultPorts.Snmp, community, SnmpTimeoutMs, ct)
                    .ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                FileLogger.Debug($"SNMP query failed: {ex.SocketErrorCode}");
                return null;
            }
        }

        var results = await Task.WhenAll(DefaultSnmpCommunities.Select(QueryAsync)).ConfigureAwait(false);

        var accepted = DefaultSnmpCommunities
            .Where((_, index) => results[index] == CredCheckResult.Accepted)
            .ToList();
        var answered = accepted.Count > 0 || results.Contains(CredCheckResult.Rejected);
        return (answered, accepted);
    }

    /// <summary>
    /// Tests SNMP services for default community strings (public, private, community).
    /// </summary>
    private async Task CheckSnmpCommunityAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var answers = new (bool Answered, List<string> Accepted)[hosts.Count];

        // SNMP agents listen on UDP, so no TCP port list says which host runs one: all are asked.
        await Parallel.ForEachAsync(
            Enumerable.Range(0, hosts.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = ct },
            async (index, token) =>
                answers[index] = await QueryDefaultCommunitiesAsync(hosts[index].IpAddress, token)
                    .ConfigureAwait(false)).ConfigureAwait(false);

        var vulnerableCount = 0;
        var checkedCount = 0;

        for (var i = 0; i < hosts.Count; i++)
        {
            var host = hosts[i];
            var (answered, foundCommunities) = answers[i];
            if (!answered) continue;

            checkedCount++;
            if (foundCommunities.Count > 0)
            {
                vulnerableCount++;
                check.Evidence.Add(new AuditEvidence(
                    host.IpAddress,
                    () => _countLocalizer.FormatCount(
                        foundCommunities.Count,
                        "AuditEvidenceSnmpDefaultOne",
                        "AuditEvidenceSnmpDefault",
                        string.Join(", ", foundCommunities.Select(c => $"\"{c}\""))))
                {
                    RawData = host.SnmpInfo is not null
                        ? $"SysDescr: {host.SnmpInfo.SysDescr}, SysName: {host.SnmpInfo.SysName}"
                        : "",
                });
            }
        }

        if (checkedCount == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckAcc03SummarySkip"));
        }
        else if (vulnerableCount == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckAcc03SummaryPassOne", "AuditCheckAcc03SummaryPass", checkedCount));
        }
        else
        {
            check.Status = AuditStatus.Fail;
            check.SetSummary(() => _countLocalizer.FormatCount(vulnerableCount, "AuditCheckAcc03SummaryFailOne", "AuditCheckAcc03SummaryFail", vulnerableCount, checkedCount));
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Phase 5: Operations Security (Chapter OPS - 4 checks)
    // ═══════════════════════════════════════════════════════════════════

    private AuditChapter BuildOperationsChapter() => new("OPS", () => _l("AuditChapterOperations"), "SecNumCloud 3.2 - 12.1 Operational Procedures")
    {
        Checks =
        [
            new("OPS-01", () => _l("AuditCheckOps01Name"), "12.1.1") { IsInformational = true },
            new("OPS-02", () => _l("AuditCheckOps02Name"), "12.1.2") { IsInformational = true },
            new("OPS-03", () => _l("AuditCheckOps03Name"), "12.6.1") { IsInformational = true },
            new("OPS-04", () => _l("AuditCheckOps04Name"), "12.1.3") { IsInformational = true },
        ],
    };

    private async Task RunOperationsChecksAsync(
        AuditChapter chapter,
        List<HostScanResult> hosts,
        AuditScope scope,
        NetworkScanSnapshot? snapshot,
        CancellationToken ct)
    {
        var completed = 0;
        var total = chapter.Checks.Count;

        // OPS-01: SPF/DKIM/DMARC
        var ops01 = chapter.Checks[0];
        try
        {
            await CheckEmailAuthRecordsAsync(ops01, hosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ops01.Status = AuditStatus.Error;
            string error = ex.Message;
            ops01.SetSummary(() => string.Format(_l("AuditCheckOps01Error"), error));
        }
        CheckCompleted?.Invoke(ops01);
        PhaseProgress?.Invoke(_l("AuditPhaseNameOperations"), ++completed, total);

        // OPS-02: CAA records
        var ops02 = chapter.Checks[1];
        try
        {
            await CheckCaaRecordsAsync(ops02, hosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ops02.Status = AuditStatus.Error;
            string error = ex.Message;
            ops02.SetSummary(() => string.Format(_l("AuditCheckOps02Error"), error));
        }
        CheckCompleted?.Invoke(ops02);
        PhaseProgress?.Invoke(_l("AuditPhaseNameOperations"), ++completed, total);

        // OPS-03: Known CVEs
        var ops03 = chapter.Checks[2];
        try
        {
            CheckKnownCves(ops03, hosts);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ops03.Status = AuditStatus.Error;
            string error = ex.Message;
            ops03.SetSummary(() => string.Format(_l("AuditCheckOps03Error"), error));
        }
        CheckCompleted?.Invoke(ops03);
        PhaseProgress?.Invoke(_l("AuditPhaseNameOperations"), ++completed, total);

        // OPS-04: Service inventory
        var ops04 = chapter.Checks[3];
        try
        {
            BuildServiceInventory(ops04, hosts, snapshot);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ops04.Status = AuditStatus.Error;
            string error = ex.Message;
            ops04.SetSummary(() => string.Format(_l("AuditCheckOps04Error"), error));
        }
        CheckCompleted?.Invoke(ops04);
        PhaseProgress?.Invoke(_l("AuditPhaseNameOperations"), ++completed, total);
    }

    /// <summary>
    /// Reads SPF and DMARC records of the organizational domains (the last two labels) of the names
    /// in the TLS certificates found. A lookup that fails is not read, never a missing record.
    /// DKIM is not checked: its selector cannot be discovered from outside. Informational.
    /// </summary>
    internal async Task CheckEmailAuthRecordsAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var domains = ExtractDomainsFromCertificates(hosts)
            .Select(OrganizationalDomain)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (domains.Count == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckOps01SummarySkip"));
            return;
        }

        var missingCount = 0;
        var checkedCount = 0;
        var unreadCount = 0;

        foreach (var domain in domains.Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();

            var spf = await DnsProbe(domain, DnsRecordLookup.TypeTxt, ct).ConfigureAwait(false);
            var dmarc = await DnsProbe($"_dmarc.{domain}", DnsRecordLookup.TypeTxt, ct).ConfigureAwait(false);

            if (!spf.IsAnswered || !dmarc.IsAnswered)
            {
                unreadCount++;
                check.Evidence.Add(new AuditEvidence(
                    domain,
                    () => _l("AuditEvidenceDnsLookupFailed")));
                continue;
            }

            checkedCount++;
            var missing = new List<string>();
            if (!HasRecordStartingWith(spf, "v=spf1"))
                missing.Add("SPF");
            if (!HasRecordStartingWith(dmarc, "v=DMARC1"))
                missing.Add("DMARC");

            if (missing.Count > 0)
            {
                missingCount++;
                check.Evidence.Add(new AuditEvidence(
                    domain,
                    () => _countLocalizer.FormatCount(
                        missing.Count,
                        "AuditEvidenceMissingEmailAuthOne",
                        "AuditEvidenceMissingEmailAuth",
                        string.Join(", ", missing))));
            }
        }

        if (TryApplyUnreadVerdict(check, checkedCount, unreadCount, missingCount))
        {
            return;
        }

        if (missingCount == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckOps01SummaryPassOne", "AuditCheckOps01SummaryPass", checkedCount));
        }
        else
        {
            check.Status = AuditStatus.Warning;
            check.SetSummary(() => _countLocalizer.FormatCount(missingCount, "AuditCheckOps01SummaryWarnOne", "AuditCheckOps01SummaryWarn", missingCount, checkedCount));
        }
    }

    /// <summary>
    /// Checks that a CAA record covers each name of the TLS certificates found. As certificate
    /// authorities do (RFC 8659), a name without CAA takes the record of its closest parent, up to
    /// its organizational domain. A lookup that fails is not read, never a missing record. Informational.
    /// </summary>
    internal async Task CheckCaaRecordsAsync(
        AuditCheck check, List<HostScanResult> hosts, CancellationToken ct)
    {
        var names = ExtractDomainsFromCertificates(hosts);

        if (names.Count == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckOps02SummarySkip"));
            return;
        }

        var missingCount = 0;
        var checkedCount = 0;
        var unreadCount = 0;

        foreach (var name in names.Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();

            bool? covered = false;
            foreach (var candidate in SelfAndParents(name))
            {
                var caa = await DnsProbe(candidate, DnsRecordLookup.TypeCaa, ct).ConfigureAwait(false);
                if (!caa.IsAnswered)
                {
                    covered = null;
                    break;
                }

                if (caa.Outcome == DnsLookupOutcome.Found)
                {
                    covered = caa.Records.Any(r => r.Contains(" issue", StringComparison.OrdinalIgnoreCase));
                    break;
                }
            }

            if (covered is null)
            {
                unreadCount++;
                check.Evidence.Add(new AuditEvidence(name, () => _l("AuditEvidenceDnsLookupFailed")));
                continue;
            }

            checkedCount++;
            if (covered == false)
            {
                missingCount++;
                check.Evidence.Add(new AuditEvidence(name, () => _l("AuditEvidenceNoCaa")));
            }
        }

        if (TryApplyUnreadVerdict(check, checkedCount, unreadCount, missingCount))
        {
            return;
        }

        if (missingCount == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedCount, "AuditCheckOps02SummaryPassOne", "AuditCheckOps02SummaryPass", checkedCount));
        }
        else
        {
            check.Status = AuditStatus.Warning;
            check.SetSummary(() => _countLocalizer.FormatCount(missingCount, "AuditCheckOps02SummaryWarnOne", "AuditCheckOps02SummaryWarn", missingCount, checkedCount));
        }
    }

    private static bool HasRecordStartingWith(DnsLookupResult result, string prefix) =>
        result.Records.Any(r => r.TrimStart().StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The last two labels of a name. A two-label public suffix (co.uk) is not known, so such a
    /// domain is read one label too short; the check is informational.
    /// </summary>
    internal static string OrganizationalDomain(string name)
    {
        var labels = name.TrimEnd('.').Split('.');
        return labels.Length <= 2 ? name.TrimEnd('.') : string.Join('.', labels[^2..]);
    }

    /// <summary>The name, then each parent down to its organizational domain.</summary>
    internal static IEnumerable<string> SelfAndParents(string name)
    {
        var labels = name.TrimEnd('.').Split('.');
        for (int start = 0; start <= Math.Max(0, labels.Length - 2); start++)
        {
            yield return string.Join('.', labels[start..]);
        }
    }

    /// <summary>
    /// Matches service banners against the embedded CVE database.
    /// </summary>
    private void CheckKnownCves(AuditCheck check, List<HostScanResult> hosts)
    {
        var cveCount = 0;
        var checkedServices = 0;

        foreach (var host in hosts)
        {
            foreach (var svc in host.Services.Where(s => s.IsOpen && !string.IsNullOrEmpty(s.Banner)))
            {
                checkedServices++;
                var parsed = ParseBanner(svc.Banner!);
                if (parsed is null) continue;

                var (software, version) = parsed.Value;
                if (!CveDatabase.TryGetValue(software, out var entries)) continue;
                if (string.IsNullOrEmpty(version)) continue;

                var matching = entries.Where(e => e.IsAffected(version)).ToList();
                if (matching.Count > 0)
                {
                    cveCount += matching.Count;
                    foreach (var cve in matching)
                    {
                        check.Evidence.Add(new AuditEvidence(
                            host.IpAddress,
                            () => string.Format(_l("AuditEvidenceCveMatch"),
                                svc.Port, software, version,
                                cve.Id, cve.CvssScore.ToString("F1"), cve.Severity, cve.Summary),
                            () => string.Format(_l("AuditRawAffectedVersions"), cve.AffectedVersions)));
                    }
                }
            }
        }

        if (checkedServices == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => _l("AuditCheckOps03SummarySkip"));
        }
        else if (cveCount == 0)
        {
            check.Status = AuditStatus.Pass;
            check.SetSummary(() => _countLocalizer.FormatCount(checkedServices, "AuditCheckOps03SummaryPassOne", "AuditCheckOps03SummaryPass", checkedServices));
        }
        else
        {
            // A version read from a banner misses the fixes a distribution backports: a match is a
            // lead to verify, not a proven vulnerability.
            check.Status = AuditStatus.Warning;
            check.SetSummary(() => _countLocalizer.FormatCount(cveCount, "AuditCheckOps03SummaryFailOne", "AuditCheckOps03SummaryFail", cveCount));
        }
    }

    /// <summary>
    /// Aggregates all discovered services, versions, and OS fingerprints into
    /// an informational inventory.
    /// </summary>
    internal void BuildServiceInventory(
        AuditCheck check, List<HostScanResult> hosts, NetworkScanSnapshot? snapshot)
    {
        if (hosts.Count == 0)
        {
            check.Status = AuditStatus.Skipped;
            check.SetSummary(() => NoReachedHostSummary(snapshot));
            return;
        }

        var serviceMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var osMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var host in hosts)
        {
            // Collect services
            foreach (var svc in host.Services.Where(s => s.IsOpen))
            {
                var key = svc.ServiceName ?? $"port-{svc.Port}";
                if (!string.IsNullOrEmpty(svc.Version))
                    key = $"{key}/{svc.Version}";

                serviceMap[key] = serviceMap.GetValueOrDefault(key) + 1;
            }

            // Collect OS fingerprints
            if (host.OsFingerprint is not null)
            {
                var os = host.OsFingerprint.OsGuess;
                osMap[os] = osMap.GetValueOrDefault(os) + 1;
            }
        }

        // Build evidence entries for top services
        foreach (var (service, count) in serviceMap.OrderByDescending(kv => kv.Value))
        {
            check.Evidence.Add(new AuditEvidence(
                "aggregate",
                () => _countLocalizer.FormatCount(
                    count,
                    "AuditEvidenceServiceCountOne",
                    "AuditEvidenceServiceCount",
                    service,
                    count)));
        }

        // Add OS fingerprint summary
        foreach (var (os, count) in osMap.OrderByDescending(kv => kv.Value))
        {
            check.Evidence.Add(new AuditEvidence(
                "aggregate",
                () => _countLocalizer.FormatCount(count, "AuditEvidenceOsCountOne", "AuditEvidenceOsCount", os, count)));
        }

        check.Status = AuditStatus.Pass;
        string Services() => _countLocalizer.FormatCount(
            serviceMap.Count,
            "AuditCountUniqueServicesOne",
            "AuditCountUniqueServices",
            serviceMap.Count);
        check.SetSummary(() => osMap.Count > 0
            ? string.Format(
                _l("AuditCheckOps04SummaryOs"),
                Services(),
                CountHosts(hosts.Count),
                _countLocalizer.FormatCount(osMap.Count, "AuditCountOsVariantsOne", "AuditCountOsVariants", osMap.Count))
            : string.Format(_l("AuditCheckOps04Summary"), Services(), CountHosts(hosts.Count)));
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Low-level probe helpers
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Tests whether a specific TLS/SSL protocol version is accepted by the remote host.
    /// SSL 3.0, TLS 1.0 and TLS 1.1 are asked for with a hand-built ClientHello: this computer's
    /// TLS stack may refuse to offer them, which would make every server look compliant.
    /// </summary>
    private static async Task<bool> TestTlsProtocolAsync(
        string host, int port, SslProtocols protocol, CancellationToken ct)
    {
#pragma warning disable CS0618, SYSLIB0039
        ushort? wireVersion = protocol switch
        {
            SslProtocols.Ssl3 => TlsHelloProbe.Ssl30,
            SslProtocols.Tls => TlsHelloProbe.Tls10,
            SslProtocols.Tls11 => TlsHelloProbe.Tls11,
            _ => null,
        };
#pragma warning restore CS0618, SYSLIB0039
        if (wireVersion is { } version)
        {
            var result = await TlsHelloProbe.ProbeAsync(
                host, port, version, TlsHelloProbe.VersionProbeSuites,
                TimeSpan.FromMilliseconds(DefaultTimeoutMs), ct).ConfigureAwait(false);
            return result.Verdict == TlsHelloVerdict.Accepted;
        }

        try
        {
            using var tcp = new TcpClient();
            using var timeout = new CancellationTokenSource(DefaultTimeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);

#pragma warning disable CA5397, CS0618, SYSLIB0039
            using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = protocol,
            }, linked.Token).ConfigureAwait(false);
#pragma warning restore CA5397, CS0618, SYSLIB0039
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    /// <summary>
    /// Offers the endpoint only weak cipher suites, again without each one it accepted, and returns
    /// the names of those it accepted joined with commas. Empty when it refused the first offer;
    /// null when its answer could not be read. A close without a byte counts as a refusal only
    /// when the protocol check saw this endpoint speak TLS.
    /// </summary>
    private async Task<string?> ProbeWeakCiphersAsync(string host, int port, CancellationToken ct)
    {
        var remaining = TlsHelloProbe.WeakSuites.Keys.ToList();
        var accepted = new List<string>();
        var timeout = TimeSpan.FromMilliseconds(DefaultTimeoutMs);

        while (remaining.Count > 0)
        {
            var result = await TlsHelloProbe.ProbeAsync(host, port, TlsHelloProbe.Tls12, remaining, timeout, ct)
                .ConfigureAwait(false);

            // A weak suite chosen at any version is a finding: a TLS 1.0-only server answers a
            // TLS 1.2 offer with its own version and still names the suite it picked.
            if (result.CipherSuite is { } suite
                && TlsHelloProbe.WeakSuites.TryGetValue(suite, out var name)
                && remaining.Remove(suite))
            {
                accepted.Add(name);
                continue;
            }

            bool unread = result.Verdict == TlsHelloVerdict.Unread
                || (result.Verdict == TlsHelloVerdict.Closed && !_tlsHandshakes.ContainsKey((host, port)));
            if (unread && accepted.Count == 0)
            {
                return null;
            }

            break;
        }

        return string.Join(", ", accepted);
    }

    /// <summary>Reads the server's key exchange offer; null when it cannot be read.</summary>
    private static async Task<SshKexInitSnapshot?> ReadSshAlgorithmsAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            return await SshKexInitProbe.ProbeAsync(
                host, port, timeout: TimeSpan.FromMilliseconds(SshTimeoutMs), cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens an SSH key exchange that offers only RSA host key algorithms and reads the size of the
    /// key the server presents. The key is refused as soon as it arrives, so no credential is sent.
    /// Null when no RSA key was received.
    /// </summary>
    private static async Task<int?> ReadRsaHostKeyBitsAsync(string host, int port, CancellationToken ct)
    {
        int? bits = null;
        var connInfo = new Renci.SshNet.ConnectionInfo(
            host, port, "audit", new Renci.SshNet.NoneAuthenticationMethod("audit"))
        {
            Timeout = TimeSpan.FromMilliseconds(SshTimeoutMs),
        };

        foreach (var name in connInfo.HostKeyAlgorithms.Keys.Where(n => !IsRsaHostKeyAlgorithm(n)).ToList())
        {
            connInfo.HostKeyAlgorithms.Remove(name);
        }

        using var client = new Renci.SshNet.SshClient(connInfo);
        client.HostKeyReceived += (_, e) =>
        {
            bits = e.KeyLength;
            e.CanTrust = false;
        };

        try
        {
            await Task.Run(() => client.Connect(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The refused key ends the connection: the size was read before that, or not at all.
        }

        return bits is > 0 ? bits : null;
    }

    /// <summary>
    /// Sends a HEAD request via raw TCP (with optional TLS) and parses response headers.
    /// </summary>
    internal static Task<Dictionary<string, string>> FetchHttpHeadersAsync(
        string host, int port, bool useTls, CancellationToken ct) =>
        FetchHttpHeadersAsync(host, port, useTls, ct, TimeProvider.System);

    /// <summary>
    /// The same request with the clock of its own timeout supplied, so a test does not depend on the wall clock.
    /// </summary>
    internal static async Task<Dictionary<string, string>> FetchHttpHeadersAsync(
        string host, int port, bool useTls, CancellationToken ct, TimeProvider timeProvider)
    {
        try
        {
            return await FetchHttpHeadersCoreAsync(host, port, useTls, ct, timeProvider).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // The probe ran out of its own time: that is an unreadable endpoint, not the caller cancelling.
            throw new TimeoutException("The HTTP headers were not received in time.", ex);
        }
    }

    private static async Task<Dictionary<string, string>> FetchHttpHeadersCoreAsync(
        string host, int port, bool useTls, CancellationToken ct, TimeProvider timeProvider)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Prevent CRLF injection in HTTP Host header
        host = host.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);

        using var tcp = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(DefaultTimeoutMs), timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        await tcp.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);

        Stream stream = tcp.GetStream();
        SslStream? sslStream = null;

        if (useTls)
        {
            sslStream = new SslStream(stream, leaveInnerStreamOpen: true, userCertificateValidationCallback: (_, _, _, _) => true);
            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
            }, linked.Token).ConfigureAwait(false);
            stream = sslStream;
        }

        try
        {
            var request = $"HEAD / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), linked.Token)
                .ConfigureAwait(false);

            var buf = new byte[4096];
            var totalRead = 0;
            var sb = new StringBuilder();

            // Read until end of headers or buffer full
            while (totalRead < buf.Length)
            {
                var read = await stream.ReadAsync(buf.AsMemory(totalRead), linked.Token)
                    .ConfigureAwait(false);
                if (read == 0) break;
                totalRead += read;

                sb.Append(Encoding.ASCII.GetString(buf, totalRead - read, read));
                if (sb.ToString().Contains("\r\n\r\n")) break;
            }

            // Parse header lines
            var raw = sb.ToString();
            var headerEnd = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0) headerEnd = raw.Length;
            var headerBlock = raw[..headerEnd];

            // A reply with no status line is not an HTTP answer: it must not read as "every header missing".
            if (!headerBlock.StartsWith(HttpStatusLinePrefix, StringComparison.Ordinal))
                throw new InvalidDataException("The reply is not an HTTP response.");

            foreach (var line in headerBlock.Split("\r\n"))
            {
                var colon = line.IndexOf(':');
                if (colon > 0)
                {
                    var name = line[..colon].Trim();
                    var value = line[(colon + 1)..].Trim();
                    headers[name] = value;
                }
            }

            return headers;
        }
        finally
        {
            if (sslStream is not null)
                await sslStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tests SSH password authentication via SSH.NET (Renci). A failure that is not an
    /// authentication refusal is not tested, never a refused credential.
    /// </summary>
    private async Task<CredCheckResult> TestSshCredentialAsync(
        string host, int port, string user, string pass, CancellationToken ct)
    {
        // The host key arrives during key exchange, before any credential: a failure before it
        // stops the port, one after it does not.
        var hostKeyReceived = false;
        try
        {
            var connInfo = new Renci.SshNet.PasswordConnectionInfo(host, port, user, pass)
            {
                Timeout = TimeSpan.FromMilliseconds(SshTimeoutMs),
            };

            using var client = new Renci.SshNet.SshClient(connInfo);
            _hostKeyPins.Attach(client, host, port);
            client.HostKeyReceived += (_, _) => hostKeyReceived = true;
            await Task.Run(() => client.Connect(), ct).ConfigureAwait(false);
            try
            {
                client.Disconnect();
            }
            catch (Exception)
            {
                // The login was accepted; a failed disconnect changes nothing.
            }

            return CredCheckResult.Accepted;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return CredentialCheckFailureClassifier.Classify(ex, beforeCredential: !hostKeyReceived);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // A failure that raced the cancellation is the cancellation, not a result.
            throw new OperationCanceledException(ct);
        }
    }

    /// <summary>The evidence line of a service whose credentials were not tested, with a fixed reason.</summary>
    internal AuditEvidence NotTestedEvidence(string host, int port, CredCheckResult result) => new(
        host,
        () => string.Format(_l("AuditEvidenceAcc01NotTested"), port, _l(NotTestedReasonKey(result.Reason))));

    /// <summary>The key of the fixed text that says why a credential was not tested; never a failure message.</summary>
    private static string NotTestedReasonKey(CredCheckNotTestedReason reason) => reason switch
    {
        CredCheckNotTestedReason.ConnectFailed => "AuditAcc01NotTestedReasonConnectFailed",
        CredCheckNotTestedReason.TimedOut => "AuditAcc01NotTestedReasonTimedOut",
        CredCheckNotTestedReason.ConnectionLost => "AuditAcc01NotTestedReasonConnectionLost",
        CredCheckNotTestedReason.UnexpectedReply => "AuditAcc01NotTestedReasonUnexpectedReply",
        CredCheckNotTestedReason.NoAuthenticationRequired => "AuditAcc01NotTestedReasonNoAuthenticationRequired",
        CredCheckNotTestedReason.PasswordNotSent => "AuditAcc01NotTestedReasonPasswordNotSent",
        CredCheckNotTestedReason.AuthMethodNotOffered => "AuditAcc01NotTestedReasonAuthMethodNotOffered",
        _ => "AuditAcc01NotTestedReasonUnexpected",
    };

    // ═══════════════════════════════════════════════════════════════════
    //  Domain extraction from certificates
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Extracts unique domain names from TLS certificates found during scanning.
    /// Filters out wildcard prefixes and IP addresses.
    /// </summary>
    private static HashSet<string> ExtractDomainsFromCertificates(List<HostScanResult> hosts)
    {
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var host in hosts)
        {
            foreach (var svc in host.Services.Where(s => s.Certificate is not null))
            {
                var cert = svc.Certificate!;

                // Extract from Subject CN
                var cn = ExtractCnFromSubject(cert.Subject);
                if (cn is not null)
                    TryAddDomain(domains, cn);

                // Extract from SANs
                foreach (var san in cert.SubjectAltNames)
                {
                    TryAddDomain(domains, san);
                }
            }
        }

        return domains;
    }

    private static string? ExtractCnFromSubject(string subject)
    {
        var match = CnRegex.Match(subject);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static void TryAddDomain(HashSet<string> domains, string value)
    {
        // Strip wildcard prefix
        var domain = value.TrimStart('*', '.');

        // Skip IP addresses and localhost
        if (string.IsNullOrWhiteSpace(domain)) return;
        if (domain.All(c => char.IsDigit(c) || c == '.')) return;
        if (System.Net.IPAddress.TryParse(domain, out _)) return;
        if (domain.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return;

        // Must contain at least one dot (proper domain)
        if (domain.Contains('.'))
            domains.Add(domain);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Banner parsing & CVE version comparison
    // ═══════════════════════════════════════════════════════════════════

    private static (string Software, string Version)? ParseBanner(string input)
    {
        foreach (var (pattern, software) in BannerPatterns)
        {
            var match = pattern.Match(input);
            if (match.Success)
            {
                var version = match.Groups.Count > 1 && match.Groups[1].Success
                    ? NormalizeVersion(match.Groups[1].Value)
                    : "";
                return (software, version);
            }
        }
        return null;
    }

    /// <summary>
    /// Strips non-numeric suffixes from version strings: "8.9p1" becomes "8.9".
    /// </summary>
    private static string NormalizeVersion(string raw)
    {
        var sb = new StringBuilder();
        var lastWasDot = false;

        foreach (var c in raw)
        {
            if (char.IsDigit(c))
            {
                sb.Append(c);
                lastWasDot = false;
            }
            else if (c == '.' && !lastWasDot && sb.Length > 0)
            {
                sb.Append('.');
                lastWasDot = true;
            }
            else
            {
                break;
            }
        }

        return sb.ToString().TrimEnd('.');
    }

    private static bool VersionBelow(string version, string threshold)
    {
        var v = ParseVersion(version);
        var t = ParseVersion(threshold);
        return v.Length > 0 && t.Length > 0 && CompareVersions(v, t) < 0;
    }

    private static bool VersionInRange(string version, string from, string to)
    {
        var v = ParseVersion(version);
        var f = ParseVersion(from);
        var t = ParseVersion(to);
        return v.Length > 0 && f.Length > 0 && t.Length > 0
            && CompareVersions(v, f) >= 0 && CompareVersions(v, t) <= 0;
    }

    private static bool VersionEquals(string version, string target)
    {
        var v = ParseVersion(version);
        var t = ParseVersion(target);
        return v.Length > 0 && t.Length > 0 && CompareVersions(v, t) == 0;
    }

    private static int[] ParseVersion(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return [];

        var normalized = NormalizeVersion(v);
        if (string.IsNullOrEmpty(normalized)) return [];

        var parts = normalized.Split('.');
        var result = new List<int>(parts.Length);

        foreach (var part in parts)
        {
            if (int.TryParse(part, out var n))
                result.Add(n);
        }

        return [.. result];
    }

    private static int CompareVersions(int[] a, int[] b)
    {
        var maxLen = Math.Max(a.Length, b.Length);
        for (var i = 0; i < maxLen; i++)
        {
            var va = i < a.Length ? a[i] : 0;
            var vb = i < b.Length ? b[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }
}
