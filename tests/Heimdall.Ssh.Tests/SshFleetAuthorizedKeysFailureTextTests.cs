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

using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

public sealed class SshFleetAuthorizedKeysFailureTextTests
{
    private const string RawText = "raw-library-text-with-secret-host";

    private static SshFleetAuthorizedKeysTarget Target() =>
        new("s1", "Prod-A", new SshConnectionParams { Host = "a.example", Username = "ops" });

    [Fact]
    public async Task ScanFleetAsync_ARunnerThatThrows_KeepsTheExceptionMessageOutOfTheRowAndTheExports()
    {
        var results = await SshFleetAuthorizedKeysService.ScanFleetAsync(
            [Target()],
            query: null,
            new HostKeyStore(),
            new RejectingVerifier(),
            listRunner: (_, _) => throw new InvalidOperationException(RawText));

        var row = Assert.Single(results);
        Assert.False(row.Success);
        Assert.Null(row.ErrorMessage);
        Assert.Equal(SshAuthorizedKeysErrorCode.ConnectionFailed, row.ErrorCode);
        Assert.DoesNotContain(RawText, SshFleetAuthorizedKeysService.FormatCsvReport(results), StringComparison.Ordinal);
        Assert.DoesNotContain(RawText, SshFleetAuthorizedKeysService.FormatMarkdownReport(results), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RevokeSelectedAsync_ARunnerThatThrows_KeepsTheExceptionMessageOutOfTheMutation()
    {
        var entry = SshAuthorizedKeysService.ParseLines(
            SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "k").PublicKeyOpenSsh + "\n")[0];

        var results = await SshFleetAuthorizedKeysService.RevokeSelectedAsync(
            [(Target(), entry)],
            allowRemoveLastKey: false,
            new HostKeyStore(),
            new RejectingVerifier(),
            revokeRunner: (_, _, _, _) => throw new InvalidOperationException(RawText));

        var row = Assert.Single(results);
        Assert.False(row.Mutation.Success);
        Assert.Null(row.Mutation.ErrorMessage);
        Assert.Equal(SshAuthorizedKeysErrorCode.ConnectionFailed, row.Mutation.ErrorCode);
    }

    [Fact]
    public async Task Exports_ForAFailedHost_ShowTheFixedReasonCodeNotTheRawMessage()
    {
        var results = await SshFleetAuthorizedKeysService.ScanFleetAsync(
            [Target()],
            query: null,
            new HostKeyStore(),
            new RejectingVerifier(),
            listRunner: (_, _) => Task.FromResult(new SshAuthorizedKeysListResult(
                false, [], RawText, SshAuthorizedKeysErrorCode.RemoteCommandFailed)));

        Assert.Null(Assert.Single(results).ErrorMessage);
        string csv = SshFleetAuthorizedKeysService.FormatCsvReport(results);
        string md = SshFleetAuthorizedKeysService.FormatMarkdownReport(results);

        Assert.DoesNotContain(RawText, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(RawText, md, StringComparison.Ordinal);
        Assert.Contains("RemoteCommandFailed", csv, StringComparison.Ordinal);
        Assert.Contains("RemoteCommandFailed", md, StringComparison.Ordinal);
    }

    private sealed class RejectingVerifier : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
            => Task.FromResult(HostKeyDecision.Reject);
    }
}
