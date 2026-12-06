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

/// <summary>
/// A removal target that holds a carriage return or a NUL character is refused with its own reason,
/// so the dialog can tell the user what is wrong with the line; a blank or multi-line target keeps
/// the generic refusal.
/// </summary>
public sealed class AuthorizedKeysRemovalControlCharacterTests
{
    [Theory]
    [InlineData("ssh-ed25519 AAAA\r")]
    [InlineData("ssh-ed25519 AA\rAA")]
    [InlineData("ssh-ed25519 AAAA\0")]
    public void ALineWithACarriageReturnOrNul_IsRefusedAsAControlCharacter(string exact)
    {
        var key = NewKey();

        var thrown = Assert.Throws<InvalidRemovalTargetException>(
            () => SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, exact));

        Assert.Equal(InvalidRemovalTargetReason.ControlCharacter, thrown.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\t")]
    [InlineData("ssh-ed25519 AAAA\nssh-ed25519 BBBB")]
    public void ABlankOrMultiLineTarget_KeepsTheGenericReason(string exact)
    {
        var key = NewKey();

        var thrown = Assert.Throws<InvalidRemovalTargetException>(
            () => SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, exact));

        Assert.Equal(InvalidRemovalTargetReason.Unusable, thrown.Reason);
    }

    [Theory]
    [InlineData("ssh-ed25519 AAAA\r", SshAuthorizedKeysErrorCode.InvalidTargetControlCharacter)]
    [InlineData("ssh-ed25519 AAAA\0", SshAuthorizedKeysErrorCode.InvalidTargetControlCharacter)]
    [InlineData("  ", SshAuthorizedKeysErrorCode.InvalidTarget)]
    [InlineData("a\nb", SshAuthorizedKeysErrorCode.InvalidTarget)]
    public async Task TheServiceReportsTheReasonAsItsOwnErrorCode_WithoutConnecting(
        string exact,
        SshAuthorizedKeysErrorCode expected)
    {
        var key = NewKey();
        var conn = new SshConnectionParams { Host = "example.invalid", Username = "ops" };

        var single = await SshAuthorizedKeysService.RemoveKeyAsync(
            conn, key.Type, key.Blob, false, new HostKeyStore(), new RejectingVerifier(), exactRawLine: exact);
        Assert.False(single.Success);
        Assert.Equal(expected, single.ErrorCode);

        var combined = await SshAuthorizedKeysService.RemoveKeyAndListAsync(
            conn, key.Type, key.Blob, false, new HostKeyStore(), new RejectingVerifier(), exactRawLine: exact);
        Assert.False(combined.Mutation.Success);
        Assert.Equal(expected, combined.Mutation.ErrorCode);
    }

    private static (string Type, string Blob) NewKey()
    {
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "ops@host");
        string[] parts = pair.PublicKeyOpenSsh.Trim().Split(' ', 3);
        return (parts[0], parts[1]);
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
