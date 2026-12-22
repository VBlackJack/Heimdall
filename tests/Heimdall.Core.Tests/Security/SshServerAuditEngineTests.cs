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

using Heimdall.Core.Security;

namespace Heimdall.Core.Tests.Security;

public sealed class SshServerAuditEngineTests
{
    [Fact]
    public void Evaluate_ModernPqStrictKexServer_GradesAPlusAndAnssiCompliant()
    {
        var snap = new SshKexInitSnapshot(
            "srv.corp.local",
            22,
            "SSH-2.0-OpenSSH_9.9",
            ["mlkem768x25519-sha256", "curve25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519", "rsa-sha2-512"],
            ["chacha20-poly1305@openssh.com", "aes256-gcm@openssh.com"],
            ["chacha20-poly1305@openssh.com", "aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com", "hmac-sha2-256-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com", "hmac-sha2-256-etm@openssh.com"],
            ["none", "zlib@openssh.com"],
            ["none", "zlib@openssh.com"]);

        var report = SshServerAuditEngine.Evaluate(snap);

        Assert.Equal(SshAuditGrade.APlus, report.Grade);
        Assert.True(report.HasPostQuantumKex);
        Assert.True(report.HasStrictKex);
        Assert.True(report.IsAnssiCompliant);
    }

    [Fact]
    public void Evaluate_LegacyServerWithSha1AndDss_GradesFAndFlagsAnssiFail()
    {
        var snap = new SshKexInitSnapshot(
            "legacy.corp",
            22,
            "SSH-2.0-OpenSSH_5.3",
            ["diffie-hellman-group1-sha1", "diffie-hellman-group14-sha1"],
            ["ssh-dss", "ssh-rsa"],
            ["3des-cbc", "aes128-cbc"],
            ["3des-cbc", "aes128-cbc"],
            ["hmac-sha1", "hmac-md5"],
            ["hmac-sha1", "hmac-md5"],
            ["none", "zlib"],
            ["none", "zlib"]);

        var report = SshServerAuditEngine.Evaluate(snap);

        Assert.Equal(SshAuditGrade.F, report.Grade);
        Assert.False(report.IsAnssiCompliant);
        Assert.False(report.HasPostQuantumKex);
        Assert.Contains(report.Findings, f => f.Code == "INSECURE_ALGORITHMS");
    }

    [Fact]
    public void FormatExports_HtmlEncodesAndNeutralizesCsvFormulas()
    {
        var snap = new SshKexInitSnapshot(
            "=evil.host",
            22,
            "SSH-2.0-<script>alert(1)</script>",
            ["curve25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-256-etm@openssh.com"],
            ["hmac-sha2-256-etm@openssh.com"],
            ["none"],
            ["none"]);

        var report = SshServerAuditEngine.Evaluate(snap);
        string html = SshServerAuditEngine.FormatHtmlReport(report);
        string csv = SshServerAuditEngine.FormatCsvReport(report);

        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("\"'=evil.host\"", csv, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_ServerWithNonEtmMacOrDhGroup14_IsNotAnssiCompliantAndCannotEarnAPlus()
    {
        var snap = new SshKexInitSnapshot(
            "mixed.corp.local",
            22,
            "SSH-2.0-OpenSSH_9.9",
            ["mlkem768x25519-sha256", "diffie-hellman-group14-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com", "hmac-sha2-256"],
            ["hmac-sha2-512-etm@openssh.com", "hmac-sha2-256"],
            ["none"],
            ["none"]);

        var report = SshServerAuditEngine.Evaluate(snap);

        Assert.False(report.IsAnssiCompliant);
        Assert.NotEqual(SshAuditGrade.APlus, report.Grade);
        Assert.Equal(SshAuditGrade.A, report.Grade);
    }

    [Fact]
    public void FormatBatchExports_HtmlEncodesAndNeutralizesCsvFormulasForFleet()
    {
        var snap = new SshKexInitSnapshot(
            "srv1.corp",
            22,
            "SSH-2.0-OpenSSH_9.9",
            ["mlkem768x25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["none"],
            ["none"]);
        var report = SshServerAuditEngine.Evaluate(snap);

        SshFleetServerAuditEntry[] entries =
        [
            new("=Prod1", "srv1.corp", 22, "Bastion", report),
            new("Down<script>", "srv2.corp", 2222, null, null, "Connection refused")
        ];

        string csv = SshServerAuditEngine.FormatBatchCsvReport(entries);
        string html = SshServerAuditEngine.FormatBatchHtmlReport(entries);

        Assert.Contains("\"'=Prod1\"", csv, StringComparison.Ordinal);
        Assert.Contains("\"ERROR\"", csv, StringComparison.Ordinal);
        Assert.Contains("Connection refused", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Down&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("ANSSI PASS: 1", html, StringComparison.Ordinal);
    }

    [Fact]
    public void GenerateHardeningDropIn_IncludesValidationHeaderAndSanitizesBanner()
    {
        var snap = new SshKexInitSnapshot(
            "srv.corp\r\nPermitRootLogin yes",
            22,
            "SSH-2.0-OpenSSH_9.9\nInjected",
            ["curve25519-sha256"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["none"],
            ["none"]);
        var report = SshServerAuditEngine.Evaluate(snap);

        string dropIn = SshServerAuditEngine.GenerateHardeningDropIn(report);

        Assert.Contains("sudo sshd -t -f /etc/ssh/sshd_config", dropIn, StringComparison.Ordinal);
        Assert.Contains("\nKexAlgorithms curve25519-sha256\n", dropIn.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("mlkem", dropIn, StringComparison.Ordinal);
        Assert.DoesNotContain("\nPermitRootLogin yes", dropIn, StringComparison.Ordinal);
        Assert.DoesNotContain("\nInjected", dropIn, StringComparison.Ordinal);
    }

    [Fact]
    public void CompareAgainstBaseline_ClassifiesImprovedRegressedUnchangedAndNew()
    {
        var strongSnap = new SshKexInitSnapshot(
            "host-a",
            22,
            "SSH-2.0-OpenSSH_9.9",
            ["mlkem768x25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["none"],
            ["none"]);
        var weakSnap = new SshKexInitSnapshot(
            "host-b",
            22,
            "SSH-2.0-OpenSSH_7.4",
            ["diffie-hellman-group1-sha1"],
            ["ssh-dss"],
            ["3des-cbc"],
            ["3des-cbc"],
            ["hmac-sha1"],
            ["hmac-sha1"],
            ["none"],
            ["none"]);

        var strongReport = SshServerAuditEngine.Evaluate(strongSnap);
        var weakReport = SshServerAuditEngine.Evaluate(weakSnap);

        var previous = SshServerAuditEngine.DeserializeBaselineJson(
            SshServerAuditEngine.SerializeBaselineJson(
            [
                new SshFleetAuditBaselineEntry("host-a:22", "B", false, false, false, DateTimeOffset.UtcNow),
                new SshFleetAuditBaselineEntry("host-b:22", "A", true, false, true, DateTimeOffset.UtcNow),
                new SshFleetAuditBaselineEntry("host-c:22", "A+", true, true, true, DateTimeOffset.UtcNow)
            ]));

        SshFleetServerAuditEntry[] current =
        [
            new("A", "host-a", 22, null, strongReport),
            new("B", "host-b", 22, null, weakReport),
            new("C", "host-c", 22, null, strongReport),
            new("D", "host-d", 22, null, strongReport),
            new("E", "host-e", 22, null, null, "Timeout")
        ];

        var drift = SshServerAuditEngine.CompareAgainstBaseline(current, previous);

        Assert.Equal(1, drift.Improved);
        Assert.Equal(1, drift.Regressed);
        Assert.Equal(1, drift.Unchanged);
        Assert.Equal(1, drift.NewHosts);
        Assert.Equal(SshFleetAuditDriftStatus.Improved, drift.ByEndpoint["host-a:22"]);
        Assert.Equal(SshFleetAuditDriftStatus.Regressed, drift.ByEndpoint["host-b:22"]);
        Assert.Equal(SshFleetAuditDriftStatus.Unchanged, drift.ByEndpoint["host-c:22"]);
        Assert.Equal(SshFleetAuditDriftStatus.New, drift.ByEndpoint["host-d:22"]);
        Assert.Equal(SshFleetAuditDriftStatus.Error, drift.ByEndpoint["host-e:22"]);
    }

    [Fact]
    public void CompareAgainstBaseline_DeduplicatesSharedEndpointsAndPrefersSucceededOverError()
    {
        var strongSnap = new SshKexInitSnapshot(
            "host-dup",
            22,
            "SSH-2.0-OpenSSH_9.9",
            ["mlkem768x25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["none"],
            ["none"]);
        var strongReport = SshServerAuditEngine.Evaluate(strongSnap);
        SshFleetAuditBaselineEntry[] previous =
        [
            new("host-dup:22", "B", false, false, false, DateTimeOffset.UtcNow)
        ];
        SshFleetServerAuditEntry[] current =
        [
            new("Profile1", "host-dup", 22, null, null, "Timeout"),
            new("Profile2", "host-dup", 22, null, strongReport),
            new("Profile3", "host-dup", 22, null, strongReport)
        ];

        var drift = SshServerAuditEngine.CompareAgainstBaseline(current, previous);

        Assert.Equal(1, drift.Improved);
        Assert.Equal(0, drift.Regressed);
        Assert.Equal(0, drift.Unchanged);
        Assert.Equal(0, drift.NewHosts);
        Assert.Equal(SshFleetAuditDriftStatus.Improved, drift.ByEndpoint["host-dup:22"]);
    }

    [Fact]
    public void MergeBaseline_AndBatchExports_IncludeDriftStatus()
    {
        DateTimeOffset t0 = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset t1 = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        SshFleetAuditBaselineEntry[] previous =
        [
            new("host-old:22", "A", true, false, false, t0),
            new("host-a:22", "B", false, false, false, t0)
        ];
        SshFleetAuditBaselineEntry[] currentRun =
        [
            new("host-a:22", "A+", true, true, true, t1),
            new("host-b:22", "A", true, false, true, t1)
        ];

        var merged = SshServerAuditEngine.MergeBaseline(previous, currentRun);
        Assert.Equal(3, merged.Count);
        Assert.Equal("A+", Assert.Single(merged, e => e.Endpoint == "host-a:22").Grade);
        Assert.Equal("A", Assert.Single(merged, e => e.Endpoint == "host-old:22").Grade);

        var strongSnap = new SshKexInitSnapshot(
            "host-a",
            22,
            "SSH-2.0-OpenSSH_9.9",
            ["mlkem768x25519-sha256", "kex-strict-s-v00@openssh.com"],
            ["ssh-ed25519"],
            ["aes256-gcm@openssh.com"],
            ["aes256-gcm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["hmac-sha2-512-etm@openssh.com"],
            ["none"],
            ["none"]);
        var strongReport = SshServerAuditEngine.Evaluate(strongSnap);
        SshFleetServerAuditEntry[] entries =
        [
            new("HostA", "host-a", 22, null, strongReport),
            new("HostB", "host-b", 22, null, null, "Timeout")
        ];
        var drift = SshServerAuditEngine.CompareAgainstBaseline(entries, previous);

        string csv = SshServerAuditEngine.FormatBatchCsvReport(entries, drift);
        Assert.Contains("Grade,Drift,AnssiCompliant", csv, StringComparison.Ordinal);
        Assert.Contains("Improved", csv, StringComparison.Ordinal);
        Assert.Contains("Error", csv, StringComparison.Ordinal);

        string html = SshServerAuditEngine.FormatBatchHtmlReport(entries, drift);
        Assert.Contains("<th>Drift</th>", html, StringComparison.Ordinal);
        Assert.Contains("Improved", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_SameAddressBehindTwoGateways_KeepsOneEntryPerRoute()
    {
        SshFleetServerAuditEntry[] fleet = [Routed("g1"), Routed("g2", weak: true)];

        IReadOnlyList<SshFleetAuditBaselineEntry> baseline = SshServerAuditEngine.BuildBaseline(fleet);
        SshFleetAuditDriftSummary drift = SshServerAuditEngine.CompareAgainstBaseline(fleet, baseline);

        Assert.Equal(2, baseline.Count);
        Assert.Equal(2, drift.Unchanged);
    }

    [Fact]
    public void CompareAgainstBaseline_ASingleRouteReadsTheEntryWrittenWithoutGateway()
    {
        SshFleetAuditDriftSummary drift = SshServerAuditEngine.CompareAgainstBaseline(
            [Routed("g1")], [OldEntry()]);

        Assert.Equal(1, drift.Improved);
        Assert.Equal(0, drift.NewHosts);
    }

    [Theory]
    [InlineData("g2", false)]
    [InlineData("g2", true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public void CompareAgainstBaseline_SeveralRoutesDoNotShareTheOldEntry(string? otherGateway, bool otherFailed)
    {
        SshFleetServerAuditEntry other = Routed(otherGateway, failed: otherFailed);

        SshFleetAuditDriftSummary drift = SshServerAuditEngine.CompareAgainstBaseline(
            [Routed("g1"), other], [OldEntry()]);

        Assert.Equal(SshFleetAuditDriftStatus.New, drift.ByEndpoint[SshServerAuditEngine.FormatEndpointKey("10.0.0.5", 22, "g1")]);
    }

    [Fact]
    public void MergeBaseline_DropsTheOldEntryOnceAGatewayEntryReplacesIt()
    {
        SshFleetServerAuditEntry[] fleet = [Routed("g1")];

        var merged = SshServerAuditEngine.MergeBaseline([OldEntry()], SshServerAuditEngine.BuildBaseline(fleet), fleet);

        Assert.DoesNotContain(merged, e => e.Endpoint == "10.0.0.5:22");
        Assert.Single(merged);
    }

    [Fact]
    public void MergeBaseline_KeepsTheOldEntryWhileADirectHostUsesTheAddress()
    {
        SshFleetServerAuditEntry[] fleet = [Routed("g1"), Routed(null, failed: true)];

        var merged = SshServerAuditEngine.MergeBaseline([OldEntry()], SshServerAuditEngine.BuildBaseline(fleet), fleet);

        Assert.Contains(merged, e => e.Endpoint == "10.0.0.5:22");
    }

    [Fact]
    public void MergeBaseline_KeepsTheOldEntryWhenNoGatewayEntryWasWritten()
    {
        SshFleetServerAuditEntry[] fleet = [Routed("g1", failed: true)];

        var merged = SshServerAuditEngine.MergeBaseline([OldEntry()], SshServerAuditEngine.BuildBaseline(fleet), fleet);

        Assert.Contains(merged, e => e.Endpoint == "10.0.0.5:22");
    }

    private static SshFleetAuditBaselineEntry OldEntry()
        => new("10.0.0.5:22", "F", false, false, false, DateTimeOffset.UtcNow);

    private static SshFleetServerAuditEntry Routed(string? gatewayId, bool weak = false, bool failed = false)
    {
        SshKexInitSnapshot snapshot = ModernSnapshot(
            weak ? ["diffie-hellman-group1-sha1"] : ["curve25519-sha256", "kex-strict-s-v00@openssh.com"]);
        return new SshFleetServerAuditEntry(
            "srv",
            "10.0.0.5",
            22,
            null,
            failed ? null : SshServerAuditEngine.Evaluate(snapshot),
            failed ? "Timeout" : null,
            gatewayId);
    }

    private static SshKexInitSnapshot ModernSnapshot(string[] kex, string[]? hostKeys = null) => new(
        "srv.corp.local",
        22,
        "SSH-2.0-OpenSSH_10.0",
        kex,
        hostKeys ?? ["ssh-ed25519"],
        ["aes256-gcm@openssh.com"],
        ["aes256-gcm@openssh.com"],
        ["hmac-sha2-512-etm@openssh.com"],
        ["hmac-sha2-512-etm@openssh.com"],
        ["none"],
        ["none"]);

    [Theory]
    [InlineData("mlkem768x25519-sha256")]
    [InlineData("mlkem768nistp256-sha256")]
    [InlineData("mlkem1024nistp384-sha384")]
    public void Evaluate_Rfc10042HybridKex_IsPostQuantumAndKeepsAPlus(string kex)
    {
        var report = SshServerAuditEngine.Evaluate(
            ModernSnapshot([kex, "curve25519-sha256", "kex-strict-s-v00@openssh.com"]));

        Assert.Contains(report.Algorithms, a => a.Name == kex && a.Rating == SshAlgorithmRating.PostQuantum);
        Assert.Equal(SshAuditGrade.APlus, report.Grade);
        Assert.True(report.IsAnssiCompliant);
        Assert.DoesNotContain(report.Findings, f => f.Code == "UNKNOWN_ALGORITHMS");
    }

    [Fact]
    public void Evaluate_DropbearKexGuessMarker_IsNotRatedAsAnAlgorithm()
    {
        var report = SshServerAuditEngine.Evaluate(
            ModernSnapshot(["mlkem768x25519-sha256", "kexguess2@matt.ucc.asn.au", "kex-strict-s-v00@openssh.com"]));

        Assert.DoesNotContain(report.Algorithms, a => a.Name == "kexguess2@matt.ucc.asn.au");
        Assert.Equal(SshAuditGrade.APlus, report.Grade);
        Assert.True(report.IsAnssiCompliant);
    }

    [Fact]
    public void Evaluate_UnknownAlgorithm_IsLabelledAndReportedInsteadOfSilentlyAcceptable()
    {
        var report = SshServerAuditEngine.Evaluate(
            ModernSnapshot(
                ["mlkem768x25519-sha256", "future-kex-sha512@example.org", "kex-strict-s-v00@openssh.com"],
                ["ssh-ed25519", "future-hostkey@example.org"]));

        SshAlgorithmAssessment kex = Assert.Single(report.Algorithms, a => a.Name == "future-kex-sha512@example.org");
        SshAlgorithmAssessment hostKey = Assert.Single(report.Algorithms, a => a.Name == "future-hostkey@example.org");
        Assert.Contains("Heimdall", kex.Note, StringComparison.Ordinal);
        Assert.Contains("Heimdall", hostKey.Note, StringComparison.Ordinal);

        SshAuditFinding finding = Assert.Single(report.Findings, f => f.Code == "UNKNOWN_ALGORITHMS");
        Assert.Equal(SshAuditFindingSeverity.Info, finding.Severity);
        Assert.StartsWith("2 ", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_KnownAlgorithmsOnly_HasNoUnknownFinding()
    {
        var report = SshServerAuditEngine.Evaluate(
            ModernSnapshot(["curve25519-sha256", "diffie-hellman-group14-sha256"]));

        Assert.DoesNotContain(report.Findings, f => f.Code == "UNKNOWN_ALGORITHMS");
    }
}
