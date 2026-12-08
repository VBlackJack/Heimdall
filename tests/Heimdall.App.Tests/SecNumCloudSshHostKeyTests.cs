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

using Heimdall.App.Services;
using Heimdall.Core.Discovery;
using Heimdall.Core.Security;

namespace Heimdall.App.Tests;

/// <summary>
/// CRY-04 judges the host keys an SSH server offers in its key exchange and the size of its RSA key,
/// on every port identified as SSH, instead of looking for "dsa" in the identification banner.
/// </summary>
public sealed class SecNumCloudSshHostKeyTests
{
    private const string Ip = "10.0.0.1";
    private const int SshPort = 22;
    private const int OtherSshPort = 2222;
    private const string Banner = "SSH-2.0-OpenSSH_9.6";

    [Fact]
    public async Task Cry04_AServerOfferingDsa_Fails()
    {
        var engine = Engine(["ssh-ed25519", "ssh-dss"], rsaBits: null);
        AuditCheck check = NewCheck();

        await engine.CheckSshKeyStrengthAsync(check, [Host(Open(SshPort, "ssh", null))], CancellationToken.None);

        Assert.Equal(AuditStatus.Fail, check.Status);
        Assert.Equal("AuditEvidenceWeakSshHostKeyAlgorithms", Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Cry04_AShortRsaKey_Fails()
    {
        var engine = Engine(["rsa-sha2-512", "rsa-sha2-256"], rsaBits: 1024);
        AuditCheck check = NewCheck();

        await engine.CheckSshKeyStrengthAsync(check, [Host(Open(SshPort, "ssh", null))], CancellationToken.None);

        Assert.Equal(AuditStatus.Fail, check.Status);
        Assert.Equal("AuditEvidenceShortRsaHostKey", Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Cry04_A3072BitRsaKeyWithSha2Signatures_Passes()
    {
        var engine = Engine(["rsa-sha2-512", "rsa-sha2-256", "ssh-ed25519"], rsaBits: 3072);
        AuditCheck check = NewCheck();

        await engine.CheckSshKeyStrengthAsync(check, [Host(Open(SshPort, "ssh", null))], CancellationToken.None);

        Assert.Equal(AuditStatus.Pass, check.Status);
        Assert.Equal("AuditEvidenceSshHostKeyAlgorithms", Assert.Single(check.Evidence).Detail);
    }

    [Fact]
    public async Task Cry04_AnRsaKeyWhoseSizeCannotBeRead_IsNotPassed()
    {
        var engine = Engine(["rsa-sha2-512"], rsaBits: null);
        AuditCheck check = NewCheck();

        await engine.CheckSshKeyStrengthAsync(check, [Host(Open(SshPort, "ssh", null))], CancellationToken.None);

        Assert.Equal(AuditStatus.Skipped, check.Status);
        Assert.Contains(check.Evidence, e => e.Detail == "AuditEvidenceRsaHostKeySizeNotRead");
    }

    [Fact]
    public async Task Cry04_ChecksSshOnAnotherPortIdentifiedByItsBanner()
    {
        var probedPorts = new List<int>();
        var engine = new SecNumCloudAuditEngine
        {
            SshAlgorithmsProbe = (host, port, _) =>
            {
                probedPorts.Add(port);
                return Task.FromResult<SshKexInitSnapshot?>(Snapshot(host, port, ["ssh-ed25519"]));
            },
        };
        AuditCheck check = NewCheck();

        await engine.CheckSshKeyStrengthAsync(
            check,
            [Host(Open(OtherSshPort, null, Banner), Open(8080, "http", "HTTP/1.1 200 OK"))],
            CancellationToken.None);

        Assert.Equal([OtherSshPort], probedPorts);
        Assert.Equal(AuditStatus.Pass, check.Status);
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static SecNumCloudAuditEngine Engine(IReadOnlyList<string> hostKeys, int? rsaBits) => new()
    {
        SshAlgorithmsProbe = (host, port, _) => Task.FromResult<SshKexInitSnapshot?>(Snapshot(host, port, hostKeys)),
        SshRsaKeyBitsProbe = (_, _, _) => Task.FromResult(rsaBits),
    };

    private static SshKexInitSnapshot Snapshot(string host, int port, IReadOnlyList<string> hostKeys) =>
        new(host, port, Banner, [], hostKeys, [], [], [], [], [], []);

    private static AuditCheck NewCheck() => new() { Id = "CRY-04", Name = "CRY-04", SecNumCloudClause = "0" };

    private static HostScanResult Host(params ServiceResult[] services) => new(Ip, null, true, 1, [.. services], null, []);

    private static ServiceResult Open(int port, string? name, string? banner) => new(port, true, name, banner, null, 1);
}
