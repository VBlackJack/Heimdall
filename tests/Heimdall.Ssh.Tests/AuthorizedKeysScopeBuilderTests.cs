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

using System.Text;
using Heimdall.Core.Ssh;

namespace Heimdall.Ssh.Tests;

public sealed class AuthorizedKeysScopeBuilderTests
{
    private static (string Type, string Blob, string Line) NewKey(string comment)
    {
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment);
        string line = pair.PublicKeyOpenSsh.Trim();
        string[] parts = line.Split(' ', 3);
        return (parts[0], parts[1], line);
    }

    private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void RemoveCommand_DefaultArguments_AreByteIdenticalWhateverTheDefaultFileSpelling()
    {
        var key = NewKey("ops@host");

        string baseline = SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, key.Line);
        string explicitDefault = SshAuthorizedKeysService.BuildRemoveKeyCommand(
            key.Type, key.Blob, false, key.Line, ".ssh/authorized_keys", null);

        Assert.Equal(baseline, explicitDefault);

        string script = AuthorizedKeysRemovalScript.DecodeScript(baseline);
        Assert.Contains("ak=\"$HOME/.ssh/authorized_keys\"; ", script, StringComparison.Ordinal);
        Assert.Contains("tmp=$(mktemp \"$HOME/.ssh/.authorized_keys.heimdall.XXXXXX\") || exit 1; ", script, StringComparison.Ordinal);
        Assert.DoesNotContain("nl=$(", script, StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveCommand_ForAnotherFile_WorksOnThatFileAndStagesNextToIt()
    {
        var key = NewKey("ops@host");

        string script = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, key.Line, ".ssh/authorized_keys2"));

        Assert.Contains("ak=\"$HOME/\"'.ssh/authorized_keys2'; ", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ak=\"$HOME/.ssh/authorized_keys\"", script, StringComparison.Ordinal);
        Assert.Contains("mktemp \"${ak%/*}/.authorized_keys.heimdall.XXXXXX\"", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../authorized_keys")]
    [InlineData("/etc/ssh/keys")]
    [InlineData("a b")]
    [InlineData("$(id)")]
    public void RemoveCommand_UnsafeFilePath_IsRefusedBeforeAnythingIsBuilt(string path)
    {
        var key = NewKey("ops@host");

        Assert.Throws<InvalidRemovalTargetException>(
            () => SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, key.Line, path));
    }

    [Fact]
    public void RemoveCommand_WithOtherEffectiveFiles_GuardCountsThemOnlyWhenGiven()
    {
        var key = NewKey("ops@host");

        string alone = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(key.Type, key.Blob, false, key.Line));
        string withOthers = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(
                key.Type, key.Blob, false, key.Line, ".ssh/authorized_keys", [".ssh/authorized_keys2"]));
        string allowLast = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildRemoveKeyCommand(
                key.Type, key.Blob, true, key.Line, ".ssh/authorized_keys", [".ssh/authorized_keys2"]));

        Assert.DoesNotContain("others=0", alone, StringComparison.Ordinal);
        Assert.Contains("others=0; for o in \"$HOME/\"'.ssh/authorized_keys2'; do", withOthers, StringComparison.Ordinal);
        Assert.Contains(SshAuthorizedKeysService.LastKeyRefusedMarker, withOthers, StringComparison.Ordinal);
        Assert.DoesNotContain("others=0", allowLast, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceCommand_AppendsTheNewLineToTheStagedFileAfterTheLineCountCheckAndBeforeTheSwap()
    {
        var key = NewKey("ops@host");
        string restricted = "restrict,from=\"10.0.0.1\" " + key.Line;

        string script = AuthorizedKeysRemovalScript.DecodeScript(
            SshAuthorizedKeysService.BuildReplaceKeyCommand(key.Type, key.Blob, restricted, ".ssh/authorized_keys"));

        Assert.DoesNotContain('\r', script);
        Assert.DoesNotContain('\n', script);
        Assert.Contains("mode=identity; ", script, StringComparison.Ordinal);
        Assert.Contains($"nl=$(printf '%s' '{B64(restricted)}' | base64 -d); ", script, StringComparison.Ordinal);

        int countCheck = script.IndexOf("if [ \"$cnt\" != \"$lines\" ]", StringComparison.Ordinal);
        int append = script.IndexOf("printf '%s\\n' \"$nl\" >> \"$tmp\"", StringComparison.Ordinal);
        int swap = script.IndexOf("mv -f \"$tmp\" \"$ak\"", StringComparison.Ordinal);
        Assert.True(countCheck > 0 && append > countCheck, "the append must come after the count check");
        Assert.True(swap > append, "the append must come before the swap");
        Assert.Contains("echo " + SshAuthorizedKeysService.KeyReplacedMarker, script, StringComparison.Ordinal);
        Assert.DoesNotContain("echo " + SshAuthorizedKeysService.KeyRemovedMarker, script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    public void ReplaceCommand_UnusableReplacementLine_IsRefused(string line)
    {
        var key = NewKey("ops@host");

        Assert.Throws<InvalidRemovalTargetException>(
            () => SshAuthorizedKeysService.BuildReplaceKeyCommand(key.Type, key.Blob, line, ".ssh/authorized_keys"));
    }

    [Fact]
    public void ListCommand_ReadsEveryFileInASectionAndNeverFollowsALaterSymlink()
    {
        string command = SshAuthorizedKeysService.BuildListCommand(AuthorizedKeysFileSet.Default, "ABCD1234");

        Assert.DoesNotContain('\n', command);
        Assert.Contains("ak=\"$HOME/\"'.ssh/authorized_keys'; ", command, StringComparison.Ordinal);
        Assert.Contains("ak=\"$HOME/\"'.ssh/authorized_keys2'; ", command, StringComparison.Ordinal);
        Assert.Contains("echo HEIMDALL_AK_FILE_ABCD1234 0; ", command, StringComparison.Ordinal);
        Assert.Contains("echo HEIMDALL_AK_FILE_ABCD1234 1; ", command, StringComparison.Ordinal);
        Assert.Contains("echo 'HEIMDALL_AK_FILE_ABCD1234 1 SYMLINK'", command, StringComparison.Ordinal);
        // Only the first file stops the whole listing when it is a symbolic link.
        Assert.Equal(1, CountOf(command, "exit 1"));
    }

    [Fact]
    public void ListCommand_DefaultAndSingleFileKeepTheHistoricalTextForTheLegacyOverload()
    {
        Assert.Equal(
            "ak=\"$HOME/.ssh/authorized_keys\"; " +
            "if [ -L \"$ak\" ]; then echo HEIMDALL_AK_SYMLINK; exit 1; fi; " +
            "if [ -f \"$ak\" ]; then head -c 524288 \"$ak\"; fi",
            SshAuthorizedKeysService.BuildListCommand());
    }

    [Fact]
    public void AddCommand_WithoutFiles_IsTheHistoricalText_AndWithFilesWritesToTheFirstOne()
    {
        var key = NewKey("ops@host");

        string legacy = SshAuthorizedKeysService.BuildAddKeyCommand(key.Line, null);
        Assert.Contains("ak=\"$HOME/.ssh/authorized_keys\" && ", legacy, StringComparison.Ordinal);
        Assert.Contains("grep -Ev '^[[:space:]]*(#|$)' \"$ak\" | grep -Fq -- \"$key_id\"", legacy, StringComparison.Ordinal);

        string multi = SshAuthorizedKeysService.BuildAddKeyCommand(
            key.Line, "restrict", [".ssh/authorized_keys", ".ssh/authorized_keys2"]);
        Assert.Contains("ak=\"$HOME/\"'.ssh/authorized_keys' && ", multi, StringComparison.Ordinal);
        Assert.Contains("for f in \"$ak\" \"$HOME/\"'.ssh/authorized_keys2'; do", multi, StringComparison.Ordinal);
        Assert.Contains("touch \"$ak\" && chmod 600 \"$ak\"", multi, StringComparison.Ordinal);
        Assert.Contains(SshAuthorizedKeysService.KeyExistsMarker, multi, StringComparison.Ordinal);
        Assert.Contains(SshAuthorizedKeysService.KeyAddedMarker, multi, StringComparison.Ordinal);
        Assert.Contains($"key=$(printf '%s' '{B64("restrict " + key.Line)}' | base64 -d)", multi, StringComparison.Ordinal);
    }

    [Fact]
    public void AddCommand_ForAFileOutsideDotSsh_CreatesItsDirectoryWithoutTouchingDotSsh()
    {
        var key = NewKey("ops@host");

        string command = SshAuthorizedKeysService.BuildAddKeyCommand(key.Line, null, ["keys/main"]);

        Assert.Contains("mkdir -p \"$HOME/\"'keys' && ", command, StringComparison.Ordinal);
        Assert.DoesNotContain("chmod 700", command, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseListResponse_AttributesEachLineToItsFileAndReportsALaterSymlink()
    {
        var a = NewKey("a@host");
        var b = NewKey("b@host");
        var c = NewKey("c@host");
        var files = new AuthorizedKeysFileSet([".ssh/authorized_keys", ".ssh/authorized_keys2", "extra/keys"], AuthorizedKeysFileSource.Effective);
        string output =
            "HEIMDALL_AK_FILE_ABCD1234 0\n" + a.Line + "\n\n" +
            "HEIMDALL_AK_FILE_ABCD1234 1 SYMLINK\n" +
            "HEIMDALL_AK_FILE_ABCD1234 2\n" + b.Line + "\n" + c.Line + "\n\n";

        var result = SshAuthorizedKeysService.ParseListResponse(0, output, string.Empty, files, "ABCD1234");

        Assert.True(result.Success);
        Assert.Equal(3, result.Entries.Count);
        Assert.Equal(".ssh/authorized_keys", result.Entries[0].SourceFile);
        Assert.Equal("extra/keys", result.Entries[1].SourceFile);
        Assert.Equal(1, result.Entries[1].LineNumber);
        Assert.Equal(2, result.Entries[2].LineNumber);
        Assert.Equal([".ssh/authorized_keys2"], result.NotInspected);
        Assert.Equal([".ssh/authorized_keys", "extra/keys"], result.InspectedFiles);
        Assert.Equal(AuthorizedKeysFileSource.Effective, result.FilesSource);
    }

    [Fact]
    public void ParseListResponse_APrimarySymlinkOrAFailureIsStillAFailure()
    {
        var symlink = SshAuthorizedKeysService.ParseListResponse(
            1, "HEIMDALL_AK_SYMLINK_ABCD1234\n", string.Empty, AuthorizedKeysFileSet.Default, "ABCD1234");
        Assert.False(symlink.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.SymlinkRefused, symlink.ErrorCode);

        var failed = SshAuthorizedKeysService.ParseListResponse(2, string.Empty, "boom", AuthorizedKeysFileSet.Default, "ABCD1234");
        Assert.False(failed.Success);
        Assert.Equal(SshAuthorizedKeysErrorCode.RemoteCommandFailed, failed.ErrorCode);
    }

    [Fact]
    public void ParseListResponse_TextWithoutSectionMarkersBelongsToTheFirstFile()
    {
        var a = NewKey("a@host");

        var result = SshAuthorizedKeysService.ParseListResponse(0, a.Line + "\n", string.Empty, AuthorizedKeysFileSet.Default, "ABCD1234");

        Assert.Single(result.Entries);
        Assert.Equal(".ssh/authorized_keys", result.Entries[0].SourceFile);
    }

    [Fact]
    public void ParseReplaceResponse_OnlyTheReplacedMarkerWithExitZeroIsASuccess()
    {
        Assert.True(SshAuthorizedKeysService.ParseReplaceResponse(0, "HEIMDALL_AK_REPLACED\n", string.Empty).Success);
        Assert.False(SshAuthorizedKeysService.ParseReplaceResponse(1, "HEIMDALL_AK_REPLACED\n", string.Empty).Success);
        Assert.Equal(
            SshAuthorizedKeysErrorCode.NoRemoteResult,
            SshAuthorizedKeysService.ParseReplaceResponse(0, string.Empty, string.Empty).ErrorCode);
        Assert.Equal(
            SshAuthorizedKeysErrorCode.SymlinkRefused,
            SshAuthorizedKeysService.ParseReplaceResponse(1, SshAuthorizedKeysService.SymlinkRefusedMarker, string.Empty).ErrorCode);
        Assert.Equal(
            SshAuthorizedKeysErrorCode.KeyNotFound,
            SshAuthorizedKeysService.ParseReplaceResponse(1, AuthorizedKeysRemovalScript.KeyNotFoundMarker, string.Empty).ErrorCode);
    }

    [Fact]
    public void OtherFilesInLastKeyScope_AreReturnedForAnEffectiveSetAndForTheSecondaryFileByDefault()
    {
        var effective = new AuthorizedKeysFileSet([".ssh/authorized_keys", ".ssh/authorized_keys2"], AuthorizedKeysFileSource.Effective);
        var unsupported = new AuthorizedKeysFileSet([".ssh/authorized_keys", ".ssh/authorized_keys2"], AuthorizedKeysFileSource.EffectiveUnsupported);

        Assert.Equal([".ssh/authorized_keys2"], SshAuthorizedKeysService.OtherFilesInLastKeyScope(effective, ".ssh/authorized_keys"));
        Assert.Null(SshAuthorizedKeysService.OtherFilesInLastKeyScope(AuthorizedKeysFileSet.Default, ".ssh/authorized_keys"));
        Assert.Equal([".ssh/authorized_keys"], SshAuthorizedKeysService.OtherFilesInLastKeyScope(AuthorizedKeysFileSet.Default, ".ssh/authorized_keys2"));
        Assert.Null(SshAuthorizedKeysService.OtherFilesInLastKeyScope(unsupported, ".ssh/authorized_keys2"));
        Assert.Null(SshAuthorizedKeysService.OtherFilesInLastKeyScope(effective, "elsewhere"));
        Assert.Null(SshAuthorizedKeysService.OtherFilesInLastKeyScope(
            new AuthorizedKeysFileSet([".ssh/authorized_keys"], AuthorizedKeysFileSource.Effective), ".ssh/authorized_keys"));
    }

    private static int CountOf(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
