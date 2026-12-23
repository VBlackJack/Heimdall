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

using System.IO;
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// An audit report that goes through the sentences of the engine, built offline: every probe is
/// replaced, and the only real connections are to 0.0.0.0, which fail before anything is sent.
/// </summary>
internal static class SecNumCloudReportSample
{
    /// <summary>An address no connection can reach: it is refused by this computer itself.</summary>
    private const string Nowhere = "0.0.0.0";

    private const string Ip = "10.0.0.1";

    public static async Task<AuditReport> BuildAsync(Func<string, string> localize)
    {
        var checks = new List<AuditCheck>();

        // No target reached, every chapter and check name included.
        var whole = new SecNumCloudAuditEngine(localize);
        AuditReport report = await whole.RunAuditAsync(
            new AuditScope([Nowhere], Subnet: null, GatewayId: null),
            new AuditOptions(),
            CancellationToken.None);

        var engine = Engine(localize);

        // No host found on a subnet.
        checks.AddRange(await NetworkAsync(engine, [], Snapshot([])));

        // Some targets reached, then all of them.
        var reached = Host(
            Ip,
            Open(8081, null),
            Open(8080, "http"),
            Open(443, "https", certificate: Certificate(expired: true)),
            Open(22, "ssh", "SSH-2.0-OpenSSH_8.9"),
            Open(445, "smb"));
        var down = new HostScanResult("10.0.0.2", null, false, 0, [], null, []);
        checks.AddRange(await NetworkAsync(engine, [reached, down], null));
        checks.AddRange(await NetworkAsync(
            engine,
            [reached],
            Snapshot([new VlanInfo(12, "lab", "10.0.0.0/24", null, [Ip])])));
        checks.AddRange(await NetworkAsync(engine, [reached], null));

        AuditCheck Add(string id)
        {
            var check = new AuditCheck { Id = id, Name = id, SecNumCloudClause = "0" };
            checks.Add(check);
            return check;
        }

        CancellationToken ct = CancellationToken.None;
        await engine.CheckHttpSecurityHeadersAsync(Add("NET-03"), [reached], ct);
        await engine.CheckTlsProtocolVersionsAsync(Add("CRY-01"), [reached], ct);
        await engine.CheckWeakCiphersAsync(Add("CRY-02"), [reached], ct);
        engine.CheckCertificateValidity(Add("CRY-03"), [reached]);
        await engine.CheckSshKeyStrengthAsync(Add("CRY-04"), [reached], ct);
        await engine.CheckSmbSigningAsync(Add("ACC-02"), [reached], ct);
        await engine.CheckEmailAuthRecordsAsync(Add("OPS-01"), [reached], ct);
        await engine.CheckCaaRecordsAsync(Add("OPS-02"), [reached], ct);
        Invoke(engine, "CheckKnownCves", Add("OPS-03"), new List<HostScanResult> { reached });

        // Partly read endpoints: one answers, the other does not.
        var partly = Engine(localize);
        partly.HttpHeadersProbe = (_, port, _, _) => port == 443
            ? throw new IOException("unread")
            : Task.FromResult(Headers());
        await partly.CheckHttpSecurityHeadersAsync(
            Add("NET-03"), [Host(Ip, Open(80, "http"), Open(443, "https"))], ct);
        partly.HttpHeadersProbe = (_, _, _, _) => Task.FromResult(new Dictionary<string, string>
        {
            ["Strict-Transport-Security"] = "1",
            ["Content-Security-Policy"] = "1",
            ["X-Frame-Options"] = "1",
            ["X-Content-Type-Options"] = "1",
        });
        partly.TlsProtocolProbe = (_, _, _, _) => Task.FromResult(false);
        await partly.CheckTlsProtocolVersionsAsync(Add("CRY-01"), [reached], ct);

        // OS summary with and without an operating system.
        engine.BuildServiceInventory(
            Add("OPS-04"),
            [reached with { OsFingerprint = new OsFingerprint("Linux", "banner", 80) }],
            null);
        engine.BuildServiceInventory(Add("OPS-04"), [reached], null);
        engine.BuildServiceInventory(Add("OPS-04"), [], null);

        // Credential accepted, not asked for, not tested.
        foreach (CredCheckResult http in new[]
        {
            CredCheckResult.Accepted,
            CredCheckResult.NotTested(CredCheckNotTestedReason.NoAuthenticationRequired, null, stopsPort: false),
            CredCheckResult.NotTested(CredCheckNotTestedReason.TimedOut, null, stopsPort: false),
            CredCheckResult.Rejected,
        })
        {
            var credentials = Engine(localize);
            credentials.HttpBasicProbe = (_, _, _, _, _) => Task.FromResult(http);
            await CredentialsAsync(credentials, Add("ACC-01"), [Host(Ip, Open(80, "http"))]);
        }

        // SSH: not tested, then a refused host key, then a pinned one.
        var ssh = Host(Nowhere, Open(22, "ssh"));
        await CredentialsAsync(Engine(localize), Add("ACC-01"), [ssh]);
        var refusing = Engine(localize);
        Pin(refusing, [1, 2, 3, 4]);
        Pin(refusing, [5, 6, 7, 8]);
        await CredentialsAsync(refusing, Add("ACC-01"), [ssh]);
        var pinning = Engine(localize);
        Pin(pinning, [1, 2, 3, 4]);
        await CredentialsAsync(pinning, Add("ACC-01"), [ssh]);

        report.Chapters.Add(new AuditChapter { Id = "X", Name = "X", SecNumCloudRef = "0", Checks = checks });
        report.EndTime = report.StartTime.AddSeconds(3);
        return report;
    }

    /// <summary>Every text of the report a reader sees, in the order of the report.</summary>
    public static List<string> Texts(AuditReport report) =>
    [
        .. report.Chapters.SelectMany(chapter => new[] { chapter.Name }
            .Concat(chapter.Checks.SelectMany(check => new[] { check.Name, check.Summary }
                .Concat(check.Evidence.SelectMany(e => new[] { e.Detail, e.RawData }))))),
    ];

    private static SecNumCloudAuditEngine Engine(Func<string, string> localize) => new(localize)
    {
        HttpHeadersProbe = (_, _, _, _) => Task.FromResult(Headers()),
        TlsProtocolProbe = (_, _, _, _) => Task.FromResult(true),
        CipherProbe = (_, _, _) => Task.FromResult<string?>("TLS_RSA_WITH_RC4_128_SHA"),
        SshAlgorithmsProbe = (host, port, _) => Task.FromResult<SshKexInitSnapshot?>(
            new(host, port, "SSH-2.0-OpenSSH_8.9", [], ["ssh-dss", "ssh-rsa"], [], [], [], [], [], [])),
        SshRsaKeyBitsProbe = (_, _, _) => Task.FromResult<int?>(1024),
        SmbProbe = (_, _, _) => Task.FromResult<SmbNegotiateInfo?>(
            new(null, 0x0302, SigningRequired: false, SigningEnabled: true, null, null, 0)),
        DnsProbe = (_, _, _) => Task.FromResult(DnsLookupResult.Of(DnsLookupOutcome.NoRecord)),
        HttpBasicProbe = (_, _, _, _, _) => Task.FromResult(CredCheckResult.Rejected),
    };

    private static async Task<List<AuditCheck>> NetworkAsync(
        SecNumCloudAuditEngine engine, List<HostScanResult> hosts, NetworkScanSnapshot? snapshot)
    {
        AuditChapter chapter = engine.BuildNetworkChapter();
        await engine.RunNetworkChecksAsync(chapter, hosts, snapshot, CancellationToken.None);
        return chapter.Checks;
    }

    private static Task CredentialsAsync(SecNumCloudAuditEngine engine, AuditCheck check, List<HostScanResult> hosts) =>
        (Task)Invoke(engine, "CheckDefaultCredentialsAsync", check, hosts, CancellationToken.None)!;

    private static object? Invoke(SecNumCloudAuditEngine engine, string name, params object[] arguments)
    {
        MethodInfo? method = typeof(SecNumCloudAuditEngine)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return method.Invoke(engine, arguments);
    }

    /// <summary>Shows the engine a host key, as a key exchange would; a second, different one is refused.</summary>
    private static void Pin(SecNumCloudAuditEngine engine, byte[] key)
    {
        object? pins = typeof(SecNumCloudAuditEngine)
            .GetField("_hostKeyPins", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(engine);
        Assert.NotNull(pins);
        MethodInfo? evaluate = typeof(ScanHostKeyPins)
            .GetMethod("Evaluate", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(evaluate);
        evaluate.Invoke(pins, [Nowhere, 22, "ssh-ed25519", key, null]);
    }

    private static Dictionary<string, string> Headers() => new() { ["Server"] = "test" };

    private static HostScanResult Host(string ip, params ServiceResult[] services) =>
        new(ip, null, true, 1, [.. services], null, []);

    private static ServiceResult Open(
        int port, string? name, string? banner = null, CertificateInfo? certificate = null) =>
        new(port, true, name, banner, null, 1, certificate);

    private static CertificateInfo Certificate(bool expired) => new(
        "CN=www.example.test",
        "CN=ca",
        new DateTime(2020, 1, 1),
        new DateTime(2021, 1, 1),
        expired,
        false,
        "RSA",
        "sha1RSA",
        [],
        "TLS 1.2",
        "00");

    private static NetworkScanSnapshot Snapshot(List<VlanInfo> vlans) => new(
        "snapshot",
        new DateTime(2026, 1, 1),
        new ScanProfile("10.0.0.0/24", ScanDepth.Standard, null, 1, 1, false, false),
        null,
        TimeSpan.Zero,
        [],
        vlans);
}
