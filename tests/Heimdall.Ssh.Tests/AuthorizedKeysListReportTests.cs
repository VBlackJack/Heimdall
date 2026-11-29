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

/// <summary>Files that could not be read are reported, never silently skipped; markers cannot be faked by content.</summary>
public sealed class AuthorizedKeysListReportTests
{
    private const string Nonce = "ABCD1234";

    private static readonly AuthorizedKeysFileSet TwoFiles = new(
        [".ssh/authorized_keys", ".ssh/authorized_keys2"], AuthorizedKeysFileSource.Effective);

    private static string NewKeyLine(string comment)
        => SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh.Trim();

    private static SshAuthorizedKeysListResult Parse(string output, int exit = 0, AuthorizedKeysFileSet? files = null)
        => SshAuthorizedKeysService.ParseListResponse(exit, output, string.Empty, files ?? TwoFiles, Nonce);

    [Fact]
    public void TheListCommand_ReportsAFileLongerThanTheReadLimitInsteadOfCuttingItSilently()
    {
        string command = SshAuthorizedKeysService.BuildListCommand(TwoFiles, Nonce);

        Assert.Contains("n=$(wc -c < \"$ak\" | tr -d ' \\t'); case $n in ''|*[!0-9]*) echo 'HEIMDALL_AK_FILE_ABCD1234 0 UNREADABLE';; ", command, StringComparison.Ordinal);
        Assert.Contains("*) if [ \"$n\" -le 524288 ]; then head -c 524288 ", command, StringComparison.Ordinal);
        Assert.Contains("else echo 'HEIMDALL_AK_FILE_ABCD1234 1 TRUNCATED'; fi;; esac; echo; ", command, StringComparison.Ordinal);
        Assert.Contains("echo 'HEIMDALL_AK_FILE_ABCD1234 1 UNREADABLE';; ", command, StringComparison.Ordinal);
        Assert.Contains("echo HEIMDALL_AK_SYMLINK_ABCD1234; exit 1; fi; ", command, StringComparison.Ordinal);
        Assert.DoesNotContain("echo HEIMDALL_AK_SYMLINK;", command, StringComparison.Ordinal);
    }

    [Fact]
    public void ATruncatedFile_IsNotInspectedAndHoldsNoKeyInTheList()
    {
        string a1 = NewKeyLine("a1");
        string output =
            $"HEIMDALL_AK_FILE_{Nonce} 0\n" + a1 + "\n\n" +
            $"HEIMDALL_AK_FILE_{Nonce} 1\n" +
            $"HEIMDALL_AK_FILE_{Nonce} 1 TRUNCATED\n\n";

        var result = Parse(output);

        Assert.True(result.Success);
        Assert.Single(result.Entries);
        Assert.Equal([".ssh/authorized_keys2"], result.NotInspected);
    }

    [Fact]
    public void AKeyCommentThatContainsTheSymlinkMarkerText_DoesNotFailTheListing()
    {
        string line = NewKeyLine("HEIMDALL_AK_SYMLINK");
        string output = $"HEIMDALL_AK_FILE_{Nonce} 0\n" + line + "\n\n";

        var result = Parse(output);

        Assert.True(result.Success);
        Assert.Single(result.Entries);
    }

    [Fact]
    public void OnlyTheNonceMarkerOnItsOwnLine_MakesAFailedListASymlinkRefusal()
    {
        var real = Parse($"HEIMDALL_AK_SYMLINK_{Nonce}\n", exit: 1);
        Assert.False(real.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.SymlinkRefused, real.ErrorCode);

        string forged = NewKeyLine("HEIMDALL_AK_SYMLINK_" + Nonce + " x");
        var embedded = Parse(forged + "\n", exit: 1);
        Assert.False(embedded.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.RemoteCommandFailed, embedded.ErrorCode);

        var plain = Parse("HEIMDALL_AK_SYMLINK\n", exit: 1);
        Assert.Equal(SshAuthorizedKeysErrorCode.RemoteCommandFailed, plain.ErrorCode);
    }

    [Theory]
    [InlineData("HEIMDALL_AK_FILE_ABCD1234 1\n")]
    [InlineData("HEIMDALL_AK_FILE_ABCD1234 0 SYMLINK\n")]
    [InlineData("HEIMDALL_AK_FILE_ABCD1234 0 UNREADABLE\n")]
    public void TheFirstMarkerMustBeThePlainIndexZero(string output)
    {
        var result = Parse(output);

        Assert.False(result.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.RemoteCommandFailed, result.ErrorCode);
    }

    [Fact]
    public void ANoteMustRepeatTheCurrentSectionExactlyOnce()
    {
        var three = new AuthorizedKeysFileSet([".ssh/a", ".ssh/b", ".ssh/c"], AuthorizedKeysFileSource.Effective);
        string header = $"HEIMDALL_AK_FILE_{Nonce} 0\n";

        // An unreadable note for an earlier file.
        Assert.False(Parse(header + $"HEIMDALL_AK_FILE_{Nonce} 1\nHEIMDALL_AK_FILE_{Nonce} 2\nHEIMDALL_AK_FILE_{Nonce} 1 UNREADABLE\n", files: three).Success);

        // An unreadable note right after a symbolic link of the same index.
        Assert.False(Parse(header + $"HEIMDALL_AK_FILE_{Nonce} 1 SYMLINK\nHEIMDALL_AK_FILE_{Nonce} 1 UNREADABLE\n", files: three).Success);

        // An unreadable note for a section that never started.
        Assert.False(Parse(header + $"HEIMDALL_AK_FILE_{Nonce} 2 UNREADABLE\n", files: three).Success);

        // The same note twice.
        Assert.False(Parse(header + $"HEIMDALL_AK_FILE_{Nonce} 0 UNREADABLE\nHEIMDALL_AK_FILE_{Nonce} 0 UNREADABLE\n", files: three).Success);

        // The proper shape is accepted.
        Assert.True(Parse(header + $"HEIMDALL_AK_FILE_{Nonce} 0 UNREADABLE\n", files: three).Success);
    }

    [Fact]
    public void ANotInspectedFile_IsNamedByItsDisplayPath_NotByTheExpandedOne()
    {
        var files = new AuthorizedKeysFileSet([".ssh/authorized_keys", ".ssh/keys_svc"], AuthorizedKeysFileSource.Effective)
        {
            DisplayPaths = [".ssh/authorized_keys", ".ssh/keys_%u"]
        };
        string output = $"HEIMDALL_AK_FILE_{Nonce} 0\n\nHEIMDALL_AK_FILE_{Nonce} 1 SYMLINK\n";

        var result = Parse(output, files: files);

        Assert.Equal([".ssh/keys_%u"], result.NotInspected);
        Assert.DoesNotContain("svc", string.Concat(result.NotInspected), StringComparison.Ordinal);
    }

    [Fact]
    public void RemovingTheOldCopyFromAnotherFile_KeepsTheLastKeyGuardUnlessTheServerReadsEveryFile()
    {
        var key = NewKeyLine("a");
        string[] parts = key.Split(' ');
        string defaults = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildReplaceOtherFileRemoval(parts[0], parts[1], AuthorizedKeysFileSet.Default, ".ssh/authorized_keys2"));
        string effective = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildReplaceOtherFileRemoval(parts[0], parts[1], TwoFiles, ".ssh/authorized_keys2"));

        Assert.Contains(SshAuthorizedKeysService.LastKeyRefusedMarker, defaults, StringComparison.Ordinal);
        Assert.DoesNotContain(SshAuthorizedKeysService.LastKeyRefusedMarker, effective, StringComparison.Ordinal);
    }

    [Fact]
    public void AReplacementThatLeftFilesUnreadable_IsNotReportedAsPlainlyReplaced()
    {
        var clean = SshAuthorizedKeysService.ReplaceSuccess([".ssh/authorized_keys"], []);
        var partial = SshAuthorizedKeysService.ReplaceSuccess([".ssh/authorized_keys"], [".ssh/keys_%u"]);

        Assert.Equal(AuthorizedKeysReplaceOutcomeKind.Replaced, AuthorizedKeysReplaceOutcome.Classify(clean));
        Assert.Equal(AuthorizedKeysReplaceOutcomeKind.ReplacedWithUninspectedFiles, AuthorizedKeysReplaceOutcome.Classify(partial));
        Assert.Equal([".ssh/keys_%u"], partial.NotInspected);
    }

    [Fact]
    public void ARefusedRemovalAfterTheWrite_NamesWhereTheNewLineWentAndWhereTheOldOneStayed()
    {
        var files = new AuthorizedKeysFileSet([".ssh/authorized_keys", ".ssh/keys_svc"], AuthorizedKeysFileSource.Default)
        {
            DisplayPaths = [".ssh/authorized_keys", ".ssh/keys_%u"]
        };
        var refused = new SshAuthorizedKeysMutationResult(
            false, ErrorMessage: "last", ErrorCode: SshAuthorizedKeysErrorCode.LastKeyProtected);

        var partial = SshAuthorizedKeysService.ReplacePartial(refused, [".ssh/authorized_keys"], files, ".ssh/authorized_keys", ".ssh/keys_svc");

        Assert.Equal(AuthorizedKeysReplaceOutcomeKind.OldLineKept, AuthorizedKeysReplaceOutcome.Classify(partial));
        Assert.Equal(".ssh/authorized_keys", partial.WrittenToDisplay);
        Assert.Equal(".ssh/keys_%u", partial.KeptInDisplay);

        // Any other failure stays a plain failure.
        var symlink = new SshAuthorizedKeysMutationResult(
            false, ErrorMessage: "link", ErrorCode: SshAuthorizedKeysErrorCode.SymlinkRefused);
        Assert.Equal(
            AuthorizedKeysReplaceOutcomeKind.Failed,
            AuthorizedKeysReplaceOutcome.Classify(SshAuthorizedKeysService.ReplacePartial(symlink, [], files, ".ssh/authorized_keys", ".ssh/keys_svc")));
    }

    [Fact]
    public void AFailedListWithAnotherExitStatusThanOne_IsNeverASymlinkRefusal()
    {
        var result = Parse($"HEIMDALL_AK_SYMLINK_{Nonce}\n", exit: 2);

        Assert.False(result.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.RemoteCommandFailed, result.ErrorCode);
    }

    [Fact]
    public void ReplaceIsRefusedUpFrontWhenTheFirstFileWasNotInspected()
    {
        var first = new AuthorizedKeysFileSet([".ssh/keys_svc", ".ssh/authorized_keys2"], AuthorizedKeysFileSource.Effective)
        {
            DisplayPaths = [".ssh/keys_%u", ".ssh/authorized_keys2"]
        };

        var refused = SshAuthorizedKeysService.RefuseWhenPrimaryNotInspected(first, [".ssh/keys_%u"]);

        Assert.NotNull(refused);
        Assert.False(refused.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.RemoteCommandFailed, refused.ErrorCode);
        Assert.Equal([".ssh/keys_%u"], refused.NotInspected);
        Assert.Equal(AuthorizedKeysReplaceOutcomeKind.Failed, AuthorizedKeysReplaceOutcome.Classify(refused));

        // A later file that could not be read does not refuse: the first file is the one written.
        Assert.Null(SshAuthorizedKeysService.RefuseWhenPrimaryNotInspected(first, [".ssh/authorized_keys2"]));
        Assert.Null(SshAuthorizedKeysService.RefuseWhenPrimaryNotInspected(first, []));
    }
}
