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

public sealed class AuthorizedKeysRemovalScriptTests
{
    private static (string Type, string Blob, string Line) NewKey(string comment)
    {
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment);
        string[] parts = pair.PublicKeyOpenSsh.Trim().Split(' ', 3);
        return (parts[0], parts[1], pair.PublicKeyOpenSsh.Trim());
    }

    [Fact]
    public void RemoveCommand_HasNoCarriageReturnOrLineFeed_InBothModesAndForTheRotator()
    {
        var key = NewKey("ops@host");
        var other = NewKey("new@host");

        string exact = SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, key.Line);
        string identity = SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, true);
        string rotator = SshKeyRotator.BuildRemoveOldKeyCommand(key.Line, other.Line);

        foreach (string command in new[] { exact, identity, rotator })
        {
            Assert.DoesNotContain('\r', command);
            Assert.DoesNotContain('\n', command);
            Assert.StartsWith("printf '%s' '", command, StringComparison.Ordinal);
            Assert.EndsWith("' | base64 -d | sh", command, StringComparison.Ordinal);

            string script = AuthorizedKeysRemovalScript.DecodeScript(command);
            Assert.DoesNotContain('\r', script);
            Assert.DoesNotContain('\n', script);
        }
    }

    [Fact]
    public void RemoveScript_ChecksAwk_PassesTheTargetByPrefixAssignmentAndReadsEnviron()
    {
        var key = NewKey("ops@host");

        string script = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, key.Line));

        Assert.StartsWith("command -v awk >/dev/null 2>&1 || { echo " + AuthorizedKeysRemovalScript.NoAwkMarker + "; exit 1; }; ", script, StringComparison.Ordinal);
        Assert.Contains("mode=\"$mode\" target=\"$target\" ktype=\"$ktype\" kblob=\"$kblob\" LC_ALL=C awk '", script, StringComparison.Ordinal);
        Assert.Contains("ENVIRON[\"target\"]", script, StringComparison.Ordinal);
        Assert.Contains("if (t == \"\") { bad = 1; exit 4 }", script, StringComparison.Ordinal);
        Assert.Contains("END { if (bad) exit 4;", script, StringComparison.Ordinal);
        Assert.DoesNotContain(":space:", script[script.IndexOf("awk '", StringComparison.Ordinal)..script.IndexOf("' \"$ak\"", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("[ \"$rc\" -eq 3 ]", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("ssh-ed25519 AAAA\nssh-ed25519 BBBB")]
    [InlineData("ssh-ed25519 AAAA\r")]
    [InlineData("ssh-ed25519 AAAA\0")]
    public void RemoveCommand_UnusableExactLine_IsRefusedNeverFallingBackToIdentityMode(string exact)
    {
        var key = NewKey("ops@host");

        Assert.Throws<InvalidRemovalTargetException>(
            () => SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, exact));
    }

    [Fact]
    public async Task RemoveKeyAsync_UnusableExactLine_ReturnsInvalidTargetWithoutConnecting()
    {
        var key = NewKey("ops@host");
        var conn = new SshConnectionParams { Host = "example.invalid", Username = "ops" };
        var store = new HostKeyStore();
        var verifier = new RejectingVerifier();

        var single = await SshAuthorizedKeysService.RemoveKeyAsync(
            conn, key.Type, key.Blob, false, store, verifier, exactRawLine: "  ");
        Assert.False(single.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.InvalidTarget, single.ErrorCode);

        var combined = await SshAuthorizedKeysService.RemoveKeyAndListAsync(
            conn, key.Type, key.Blob, false, store, verifier, exactRawLine: "a\nb");
        Assert.False(combined.Mutation.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.InvalidTarget, combined.Mutation.ErrorCode);
        Assert.Null(combined.List);
    }

    [Theory]
    [InlineData(SshAuthorizedKeysService.SymlinkRefusedMarker, 1, SshAuthorizedKeysErrorCode.SymlinkRefused)]
    [InlineData(SshAuthorizedKeysService.LastKeyRefusedMarker, 1, SshAuthorizedKeysErrorCode.LastKeyProtected)]
    [InlineData(SshAuthorizedKeysService.NoAwkMarker, 1, SshAuthorizedKeysErrorCode.NoAwk)]
    [InlineData(SshAuthorizedKeysService.KeyNotFoundMarker, 1, SshAuthorizedKeysErrorCode.KeyNotFound)]
    [InlineData("", 1, SshAuthorizedKeysErrorCode.RemoteCommandFailed)]
    [InlineData("", 0, SshAuthorizedKeysErrorCode.NoRemoteResult)]
    public void ParseRemoveResponse_MapsEveryMarkerToItsErrorCode(string marker, int exitStatus, SshAuthorizedKeysErrorCode expected)
    {
        var result = SshAuthorizedKeysService.ParseRemoveResponse(exitStatus, marker + "\n", string.Empty);

        Assert.False(result.Success);
        Assert.Equal(expected, result.ErrorCode);
    }

    [Fact]
    public void ParseRemoveOldKeyResponse_ExitZeroWithoutAnyMarker_IsNoRemoteResult()
    {
        var result = SshKeyRotator.ParseRemoveOldKeyResponse(0, string.Empty, string.Empty);

        Assert.False(result.Success);
        Assert.Equal(SshKeyRotationErrorCode.NoRemoteResult, result.ErrorCode);
    }

    [Fact]
    public void ParseRemoveResponse_RemovedMarkerWithExitZero_IsTheOnlySuccess()
    {
        Assert.True(SshAuthorizedKeysService.ParseRemoveResponse(0, SshAuthorizedKeysService.KeyRemovedMarker + "\n", string.Empty).Success);
        Assert.False(SshAuthorizedKeysService.ParseRemoveResponse(1, SshAuthorizedKeysService.KeyRemovedMarker + "\n", string.Empty).Success);
    }

    [Theory]
    [InlineData(SshKeyRotator.SymlinkRefusedMarker, SshKeyRotationErrorCode.SymlinkRefused)]
    [InlineData(SshKeyRotator.InvariantFailedMarker, SshKeyRotationErrorCode.InvariantFailed)]
    [InlineData(AuthorizedKeysRemovalScript.NoAwkMarker, SshKeyRotationErrorCode.NoAwk)]
    [InlineData(AuthorizedKeysRemovalScript.KeyNotFoundMarker, SshKeyRotationErrorCode.KeyNotFound)]
    public void ParseRemoveOldKeyResponse_MapsEveryMarkerToItsErrorCode(string marker, SshKeyRotationErrorCode expected)
    {
        var result = SshKeyRotator.ParseRemoveOldKeyResponse(1, marker + "\n", string.Empty);

        Assert.False(result.Success);
        Assert.Equal(expected, result.ErrorCode);
        Assert.True(SshKeyRotator.ParseRemoveOldKeyResponse(0, SshKeyRotator.OldKeyRemovedMarker + "\n", string.Empty).Success);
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
