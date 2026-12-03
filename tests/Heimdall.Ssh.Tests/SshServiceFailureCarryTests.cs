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
using System.Net.Sockets;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The key services catch a connection failure and return it with the connection failure code. They
/// also keep the classified failure, so a dialog can tell a refused connection from a changed host
/// key from a rejected key instead of showing one anonymous sentence.
/// </summary>
public sealed class SshServiceFailureCarryTests
{
    // One closed loopback port for the whole class: a port nobody listens on stays refused.
    private static readonly Lazy<int> RefusedPort = new(() =>
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    });

    private static SshConnectionParams RefusedParams(bool isolated = false) =>
        new() { Host = "127.0.0.1", Port = RefusedPort.Value, Username = "ops", DisableAgentAuthentication = isolated };

    private static (string Line, string Type, string Blob) NewKey()
    {
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "ops@host");
        string line = pair.PublicKeyOpenSsh.Trim();
        string[] parts = line.Split(' ', 3);
        return (line, parts[0], parts[1]);
    }

    private static void AssertCarried(SshAuthorizedKeysErrorCode code, SshFailureInfo? failure)
    {
        Assert.Equal(SshAuthorizedKeysErrorCode.ConnectionFailed, code);
        Assert.NotNull(failure);
        Assert.Equal(SshFailureCode.NetworkRefused, failure.Code);
    }

    [Fact]
    public async Task List_KeepsTheClassifiedFailure()
    {
        var result = await SshAuthorizedKeysService.ListAsync(RefusedParams(), new HostKeyStore(), new RejectingVerifier());

        AssertCarried(result.ErrorCode, result.Failure);
    }

    [Fact]
    public async Task Add_KeepsTheClassifiedFailure()
    {
        var key = NewKey();

        var result = await SshAuthorizedKeysService.AddKeyAsync(
            RefusedParams(), key.Line, null, new HostKeyStore(), new RejectingVerifier());

        AssertCarried(result.ErrorCode, result.Failure);
    }

    [Fact]
    public async Task Remove_KeepsTheClassifiedFailure()
    {
        var key = NewKey();

        var result = await SshAuthorizedKeysService.RemoveKeyAsync(
            RefusedParams(), key.Type, key.Blob, false, new HostKeyStore(), new RejectingVerifier());

        AssertCarried(result.ErrorCode, result.Failure);
    }

    [Fact]
    public async Task AddAndList_KeepsTheClassifiedFailure()
    {
        var key = NewKey();

        var combined = await SshAuthorizedKeysService.AddKeyAndListAsync(
            RefusedParams(), key.Line, null, new HostKeyStore(), new RejectingVerifier());

        AssertCarried(combined.Mutation.ErrorCode, combined.Mutation.Failure);
    }

    [Fact]
    public async Task ReplaceAndList_KeepsTheClassifiedFailure()
    {
        var key = NewKey();

        var combined = await SshAuthorizedKeysService.ReplaceKeyAndListAsync(
            RefusedParams(), key.Line, "no-pty", new HostKeyStore(), new RejectingVerifier());

        AssertCarried(combined.Mutation.ErrorCode, combined.Mutation.Failure);
    }

    [Fact]
    public async Task RemoveAndList_KeepsTheClassifiedFailure()
    {
        var key = NewKey();

        var combined = await SshAuthorizedKeysService.RemoveKeyAndListAsync(
            RefusedParams(), key.Type, key.Blob, false, new HostKeyStore(), new RejectingVerifier());

        AssertCarried(combined.Mutation.ErrorCode, combined.Mutation.Failure);
    }

    [Fact]
    public async Task RotationVerify_KeepsTheClassifiedFailure()
    {
        var result = await SshKeyRotator.VerifyNewKeyAsync(RefusedParams(isolated: true), new HostKeyStore(), new RejectingVerifier());

        Assert.Equal(SshKeyRotationErrorCode.ConnectionFailed, result.ErrorCode);
        Assert.NotNull(result.Failure);
        Assert.Equal(SshFailureCode.NetworkRefused, result.Failure.Code);
    }

    [Fact]
    public async Task RotationRemoveOld_KeepsTheClassifiedFailure()
    {
        var oldKey = NewKey();
        var newKey = NewKey();

        var result = await SshKeyRotator.RemoveOldKeyAsync(
            RefusedParams(), oldKey.Line, newKey.Line, new HostKeyStore(), new RejectingVerifier());

        Assert.Equal(SshKeyRotationErrorCode.ConnectionFailed, result.ErrorCode);
        Assert.NotNull(result.Failure);
        Assert.Equal(SshFailureCode.NetworkRefused, result.Failure.Code);
    }

    [Fact]
    public async Task KeyDeploy_KeepsTheClassifiedFailure()
    {
        var key = NewKey();

        var result = await SshPublicKeyDeployer.DeployAsync(
            RefusedParams(), key.Line, new HostKeyStore(), new RejectingVerifier());

        Assert.Equal(SshPublicKeyDeployErrorCode.Exception, result.ErrorCode);
        Assert.NotNull(result.Failure);
        Assert.Equal(SshFailureCode.NetworkRefused, result.Failure.Code);
    }

    [Fact]
    public void ThePrimaryFileThatWasNotInspected_IsFlaggedSoTheDialogCanKeepTheNothingChangedFact()
    {
        var first = new AuthorizedKeysFileSet([".ssh/keys_svc", ".ssh/authorized_keys2"], AuthorizedKeysFileSource.Effective)
        {
            DisplayPaths = [".ssh/keys_%u", ".ssh/authorized_keys2"]
        };

        var refused = SshAuthorizedKeysService.RefuseWhenPrimaryNotInspected(first, [".ssh/keys_%u"]);

        Assert.NotNull(refused);
        Assert.True(refused.PrimaryFileNotInspected);
        Assert.False(new SshAuthorizedKeysMutationResult(false).PrimaryFileNotInspected);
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
