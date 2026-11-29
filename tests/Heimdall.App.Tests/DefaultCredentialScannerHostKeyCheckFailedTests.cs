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
using Heimdall.App.Services;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A host key check that fails refuses the host and is reported as such, never as a rejected
/// credential; the audit makes a host key mismatch stand out as a warning.
/// </summary>
public class DefaultCredentialScannerHostKeyCheckFailedTests
{
    [Fact]
    public async Task ACheckThatFails_IsReportedAsAHostKeyCheckFailure_NotAsARejectedCredential()
    {
        using var server = new FakeSshHostKeyServer();
        var scanner = new DefaultCredentialScanner(
            gateway: null,
            hostKeyTrust: new ThrowingTrustService(),
            localize: key => key);

        CredTestResultDto first = await scanner.TestCredentialAsync(
            IPAddress.Loopback.ToString(), server.Port, "SSH", "root", "root", CancellationToken.None);
        CredTestResultDto second = await scanner.TestCredentialAsync(
            IPAddress.Loopback.ToString(), server.Port, "SSH", "admin", "admin", CancellationToken.None);

        Assert.Equal(CredTestStatus.Error, first.Status);
        Assert.Equal(DefaultCredentialScanner.HostKeyCheckFailedDetailKey, first.ErrorDetail);
        Assert.Equal(CredTestStatus.Error, second.Status);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public void TheAuditCheck_BecomesAWarning_WhenAHostKeyWasRefused()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Services", "SecNumCloudAuditEngine.cs"),
            "private async Task CheckDefaultCredentialsAsync(");

        SourceStatements.AssertStatementChain(
            logic,
            "if (hostKeyRefusals > 0 && vulnerableCount == 0)",
            "check.Status = AuditStatus.Warning;");
    }
}

file sealed class ThrowingTrustService : IHostKeyTrustService
{
    public event Action<string, HostKeyEntry>? EntryTrusted { add { } remove { } }

    public event Action<string>? EntryRemoved { add { } remove { } }

    public event Action<string, HostKeyEntry, HostKeyEntry>? EntryReplaced { add { } remove { } }

    public bool IsRevoked(string host, int port, string fingerprint) => throw new InvalidOperationException("store unavailable");

    public HostKeyEntry? GetEntry(string host, int port) => throw new InvalidOperationException("store unavailable");

    public HostKeyEntry? GetEffectiveEntry(string host, int port) => null;

    public IReadOnlyList<(string HostPort, HostKeyEntry Entry)> GetAllEntries() => [];

    public HostKeyVerifyResult Verify(string host, int port, string presentedFingerprint, string algorithm) => throw new NotSupportedException();

    public void Trust(string host, int port, string fingerprint, string algorithm, HostKeySource source, string? publicKeyBase64 = null) => throw new NotSupportedException();

    public void TrustForSession(string host, int port, string fingerprint, string algorithm, string? publicKeyBase64 = null) => throw new NotSupportedException();

    public void Import(string host, int port, string fingerprint, string algorithm, DateTimeOffset importedAt, string? publicKeyBase64 = null) => throw new NotSupportedException();

    public bool Remove(string host, int port) => false;

    public int LoadRevokedFromKnownHosts(string knownHostsContent, bool raiseEvent) => 0;
}
