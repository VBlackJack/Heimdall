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

public sealed class AuthorizedKeysListNonceTests
{
    private const string Nonce = "ABCD1234";
    private const string Forged = "00000000";

    private static readonly AuthorizedKeysFileSet TwoFiles = new(
        [".ssh/authorized_keys", ".ssh/authorized_keys2"], AuthorizedKeysFileSource.Effective);

    private static string NewKeyLine(string comment)
        => SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh.Trim();

    private static SshAuthorizedKeysListResult Parse(string output)
        => SshAuthorizedKeysService.ParseListResponse(0, output, string.Empty, TwoFiles, Nonce);

    [Fact]
    public void AForgedMarkerInsideAFile_DoesNotMoveSectionsHideKeysOrMarkAFileNotInspected()
    {
        string a1 = NewKeyLine("a1");
        string a2 = NewKeyLine("a2");
        string b1 = NewKeyLine("b1");
        string output =
            $"HEIMDALL_AK_FILE_{Nonce} 0\n" +
            a1 + "\n" +
            "HEIMDALL_AK_FILE 1\n" +
            $"HEIMDALL_AK_FILE_{Forged} 1 SYMLINK\n" +
            $"HEIMDALL_AK_FILE_{Forged} 0\n" +
            a2 + "\n\n" +
            $"HEIMDALL_AK_FILE_{Nonce} 1\n" +
            b1 + "\n\n";

        var result = Parse(output);

        Assert.True(result.Success);
        Assert.Equal(3, result.Entries.Count);
        Assert.Equal([".ssh/authorized_keys", ".ssh/authorized_keys", ".ssh/authorized_keys2"], result.Entries.Select(e => e.SourceFile));
        Assert.Empty(result.NotInspected);
    }

    [Fact]
    public void AForgedMarkerInTheSecondFile_CannotWipeTheFirstFile()
    {
        string a1 = NewKeyLine("a1");
        string b1 = NewKeyLine("b1");
        string output =
            $"HEIMDALL_AK_FILE_{Nonce} 0\n" + a1 + "\n\n" +
            $"HEIMDALL_AK_FILE_{Nonce} 1\n" +
            $"HEIMDALL_AK_FILE_{Forged} 0\n" +
            b1 + "\n\n";

        var result = Parse(output);

        Assert.True(result.Success);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(".ssh/authorized_keys", result.Entries[0].SourceFile);
        Assert.Equal(".ssh/authorized_keys2", result.Entries[1].SourceFile);
    }

    [Theory]
    [InlineData("HEIMDALL_AK_FILE_ABCD1234 2\n")]
    [InlineData("HEIMDALL_AK_FILE_ABCD1234 0\n")]
    [InlineData("HEIMDALL_AK_FILE_ABCD1234 1\nHEIMDALL_AK_FILE_ABCD1234 1\n")]
    public void AMarkerWithTheRightNonceButAnImpossibleIndex_FailsTheWholeList(string tail)
    {
        string output = $"HEIMDALL_AK_FILE_{Nonce} 0\n" + tail;

        var result = Parse(output);

        Assert.False(result.Success);
        Assert.Empty(result.Entries);
        Assert.Equal(SshAuthorizedKeysErrorCode.RemoteCommandFailed, result.ErrorCode);
    }

    [Fact]
    public void MarkersOutOfOrder_FailTheWholeList()
    {
        var three = new AuthorizedKeysFileSet([".ssh/a", ".ssh/b", ".ssh/c"], AuthorizedKeysFileSource.Effective);
        string output =
            $"HEIMDALL_AK_FILE_{Nonce} 0\nHEIMDALL_AK_FILE_{Nonce} 2\nHEIMDALL_AK_FILE_{Nonce} 1\n";

        var result = SshAuthorizedKeysService.ParseListResponse(0, output, string.Empty, three, Nonce);

        Assert.False(result.Success);
    }

    [Fact]
    public void AnUnreadableFile_IsListedAsNotInspectedAndHoldsNoKey()
    {
        string a1 = NewKeyLine("a1");
        string output =
            $"HEIMDALL_AK_FILE_{Nonce} 0\n" + a1 + "\n\n" +
            $"HEIMDALL_AK_FILE_{Nonce} 1\n" +
            "\n" +
            $"HEIMDALL_AK_FILE_{Nonce} 1 UNREADABLE\n\n";

        var result = Parse(output);

        Assert.True(result.Success);
        Assert.Single(result.Entries);
        Assert.Equal([".ssh/authorized_keys2"], result.NotInspected);
        Assert.Equal([".ssh/authorized_keys"], result.InspectedFiles);
    }

    [Fact]
    public void TheListCommand_ReportsAFailedReadInsteadOfHidingItBehindTheTrailingEcho()
    {
        string command = SshAuthorizedKeysService.BuildListCommand(TwoFiles, Nonce);

        Assert.Contains($"|| {{ echo; echo 'HEIMDALL_AK_FILE_{Nonce} 0 UNREADABLE'; }}; else echo '", command, StringComparison.Ordinal);
        Assert.Contains($"|| {{ echo; echo 'HEIMDALL_AK_FILE_{Nonce} 1 UNREADABLE'; }}; else echo '", command, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNonce_IsRandomHexAndMustBeHexInTheBuilder()
    {
        string first = SshAuthorizedKeysService.NewListNonce();
        string second = SshAuthorizedKeysService.NewListNonce();

        Assert.Equal(32, first.Length);
        Assert.All(first, c => Assert.True(char.IsAsciiHexDigit(c)));
        Assert.NotEqual(first, second);
        Assert.Throws<ArgumentException>(() => SshAuthorizedKeysService.BuildListCommand(TwoFiles, "x; rm -rf ~"));
        Assert.Throws<ArgumentException>(() => SshAuthorizedKeysService.BuildListCommand(TwoFiles, string.Empty));
    }

    [Fact]
    public void ReplaceMayEmptyAnotherFile_OnlyWhenTheServerReallyReadsThemAll()
    {
        Assert.True(SshAuthorizedKeysService.ReplaceMayEmptyOtherFile(TwoFiles));
        Assert.False(SshAuthorizedKeysService.ReplaceMayEmptyOtherFile(AuthorizedKeysFileSet.Default));
        Assert.False(SshAuthorizedKeysService.ReplaceMayEmptyOtherFile(
            new AuthorizedKeysFileSet([".ssh/authorized_keys"], AuthorizedKeysFileSource.EffectiveUnsupported)));
    }

    [Fact]
    public void TheDisplayPath_NeverCarriesTheExpandedUserName_InTheDialogOrTheReports()
    {
        string line = NewKeyLine("a1");
        var files = new AuthorizedKeysFileSet([".ssh/keys_svc"], AuthorizedKeysFileSource.Effective)
        {
            DisplayPaths = [".ssh/keys_%u"]
        };
        string output = $"HEIMDALL_AK_FILE_{Nonce} 0\n" + line + "\n\n";

        var list = SshAuthorizedKeysService.ParseListResponse(0, output, string.Empty, files, Nonce);

        var entry = Assert.Single(list.Entries);
        Assert.Equal(".ssh/keys_svc", entry.SourceFile);
        Assert.Equal("~/.ssh/keys_%u", entry.DisplayFile);
        Assert.Equal([".ssh/keys_%u"], list.InspectedFiles);

        var host = new SshFleetAuthorizedKeysHostResult("s1", "Host", "h.example", 22, [entry], 1, true)
        {
            InspectedFiles = list.InspectedFiles,
            FilesSource = list.FilesSource
        };
        string csv = SshFleetAuthorizedKeysService.FormatCsvReport([host]);
        string md = SshFleetAuthorizedKeysService.FormatMarkdownReport([host]);

        Assert.Contains("keys_%u", csv, StringComparison.Ordinal);
        Assert.Contains("keys_%u", md, StringComparison.Ordinal);
        Assert.DoesNotContain("keys_svc", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("keys_svc", md, StringComparison.Ordinal);
    }
}
