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

namespace Heimdall.Ssh.Tests;

public sealed class AuthorizedKeysFileResolverTests
{
    private const string Home = "/home/svc";

    private static string Output(string setting, string port = "22", string serverPort = "22")
        => $"HEIMDALL_AK_CTX\t{Home}\tsvc\t1001\t{serverPort}\nport {port}\nauthorizedkeysfile {setting}\n";

    private static readonly string[] DefaultPaths = [".ssh/authorized_keys", ".ssh/authorized_keys2"];

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("port 22\n")]
    [InlineData("HEIMDALL_AK_CTX\t/home/svc\tsvc\t1001\t22\n")]
    public void Parse_WithoutAnyUsableAnswer_FallsBackToTheDefaultFilesIncludingTheSecondOne(string output)
    {
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(output);

        Assert.Equal(AuthorizedKeysFileSource.Default, set.Source);
        Assert.Equal(DefaultPaths, set.RelativePaths);
    }

    [Fact]
    public void Parse_DefaultSetting_IsEffectiveWithBothDefaultFiles()
    {
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(Output(".ssh/authorized_keys .ssh/authorized_keys2"));

        Assert.Equal(AuthorizedKeysFileSource.Effective, set.Source);
        Assert.Equal(DefaultPaths, set.RelativePaths);
        Assert.Equal(".ssh/authorized_keys", set.PrimaryPath);
    }

    [Fact]
    public void Parse_ExpandsHomeUserUidAndPercentTokens()
    {
        AuthorizedKeysFileSet home = AuthorizedKeysFileResolver.Parse(Output("%h/.ssh/authorized_keys"));
        Assert.Equal(AuthorizedKeysFileSource.Effective, home.Source);
        Assert.Equal([".ssh/authorized_keys"], home.RelativePaths);

        AuthorizedKeysFileSet user = AuthorizedKeysFileResolver.Parse(Output(".ssh/keys-%u .ssh/id-%U"));
        Assert.Equal([".ssh/keys-svc", ".ssh/id-1001"], user.RelativePaths);

        // A literal percent is not a path character this resolver accepts: it falls back.
        Assert.Equal(AuthorizedKeysFileSource.Default, AuthorizedKeysFileResolver.Parse(Output(".ssh/a%%b")).Source);
    }

    [Fact]
    public void Parse_RelativePathsAreRelativeToHomeAndDuplicatesCollapse()
    {
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(Output("keys/main /home/svc/keys/main keys/other"));

        Assert.Equal(AuthorizedKeysFileSource.Effective, set.Source);
        Assert.Equal(["keys/main", "keys/other"], set.RelativePaths);
    }

    [Fact]
    public void Parse_None_IsDisabledWithNoFile()
    {
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(Output("none"));

        Assert.Equal(AuthorizedKeysFileSource.Disabled, set.Source);
        Assert.Empty(set.RelativePaths);
        Assert.Null(set.PrimaryPath);
    }

    [Theory]
    [InlineData("/etc/ssh/keys/svc")]
    [InlineData("/home/svc2/.ssh/authorized_keys")]
    [InlineData("/home/svc/../other/keys")]
    public void Parse_AbsolutePathOutsideHome_IsUnsupportedAndFallsBack(string setting)
    {
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(Output(setting));

        Assert.NotEqual(AuthorizedKeysFileSource.Effective, set.Source);
        Assert.Equal(DefaultPaths, set.RelativePaths);
    }

    [Fact]
    public void Parse_AbsolutePathOutsideHome_IsReportedAsEffectiveUnsupported()
    {
        Assert.Equal(
            AuthorizedKeysFileSource.EffectiveUnsupported,
            AuthorizedKeysFileResolver.Parse(Output("/etc/ssh/keys/svc")).Source);
    }

    [Theory]
    [InlineData("../keys")]
    [InlineData(".ssh/../../keys")]
    [InlineData("./keys")]
    [InlineData("\"quoted path\"")]
    [InlineData("'single'")]
    [InlineData(".ssh/%x")]
    [InlineData("a b c d e")]
    [InlineData(".ssh/$(id)")]
    [InlineData(".ssh/a;b")]
    public void Parse_UnsafeOrUnsupportedPatterns_FallBackToTheDefaults(string setting)
    {
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(Output(setting));

        Assert.NotEqual(AuthorizedKeysFileSource.Effective, set.Source);
        Assert.NotEqual(AuthorizedKeysFileSource.Disabled, set.Source);
        Assert.Equal(DefaultPaths, set.RelativePaths);
    }

    [Fact]
    public void Parse_OnlyTheFirstAuthorizedKeysFileLineIsUsed()
    {
        string output = Output(".ssh/first") + "authorizedkeysfile .ssh/second\n";

        Assert.Equal([".ssh/first"], AuthorizedKeysFileResolver.Parse(output).RelativePaths);
    }

    [Fact]
    public void Parse_AnAnswerFromAnotherPortIsNotTrusted()
    {
        // The session reached sshd on 2222 but the dump only describes port 22.
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(Output("keys/other", port: "22", serverPort: "2222"));

        Assert.Equal(AuthorizedKeysFileSource.Default, set.Source);
        Assert.Equal(DefaultPaths, set.RelativePaths);
    }

    [Fact]
    public void Parse_AcceptsTheMatchingPortAmongSeveral()
    {
        string output =
            "HEIMDALL_AK_CTX\t/home/svc\tsvc\t1001\t2222\nport 22\nport 2222\nauthorizedkeysfile keys/other\n";

        Assert.Equal(AuthorizedKeysFileSource.Effective, AuthorizedKeysFileResolver.Parse(output).Source);
    }

    [Theory]
    [InlineData(".ssh/authorized_keys", true)]
    [InlineData("keys/a-b_c.d@e+f", true)]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("a/../b", false)]
    [InlineData("a//b", false)]
    [InlineData("/abs", false)]
    [InlineData("a b", false)]
    [InlineData("a\n", false)]
    public void IsSafeRelativePath_AcceptsOnlyPlainPathsBelowHome(string path, bool expected)
    {
        Assert.Equal(expected, AuthorizedKeysFileResolver.IsSafeRelativePath(path));
    }

    [Fact]
    public void Parse_KeepsTheUserTokenUnexpandedInTheDisplayPathsOnly()
    {
        AuthorizedKeysFileSet set = AuthorizedKeysFileResolver.Parse(Output(".ssh/keys_%u %h/.ssh/id_%u"));

        Assert.Equal(AuthorizedKeysFileSource.Effective, set.Source);
        Assert.Equal([".ssh/keys_svc", ".ssh/id_svc"], set.RelativePaths);
        Assert.Equal([".ssh/keys_%u", ".ssh/id_%u"], set.DisplayPaths);
        Assert.DoesNotContain(set.DisplayPaths, p => p.Contains("svc", StringComparison.Ordinal));

        // Without a user token the display paths are the real ones.
        Assert.Equal(DefaultPaths, AuthorizedKeysFileSet.Default.DisplayPaths);
    }

    [Fact]
    public void ResolveScript_NeverUsesSudoAndIsFixedText()
    {
        string script = AuthorizedKeysFileResolver.ResolveScript;

        Assert.DoesNotContain("sudo", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("-T -C \"user=$u,host=$1,addr=$1\"", script, StringComparison.Ordinal);
        Assert.Contains("timeout 10", script, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', AuthorizedKeysFileResolver.ResolveCommand);
        Assert.DoesNotContain('\n', AuthorizedKeysFileResolver.ResolveCommand);
        Assert.StartsWith("printf '%s' '", AuthorizedKeysFileResolver.ResolveCommand, StringComparison.Ordinal);
    }
}
