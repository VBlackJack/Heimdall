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
/// The last-key rule of the authorized_keys2 file: by default sshd reads authorized_keys too, so its keys keep the
/// host reachable; the reverse does not hold, and an unsupported effective configuration stays per file.
/// </summary>
public sealed class AuthorizedKeysLastKeyScopeTests
{
    private const string Primary = AuthorizedKeysFileResolver.DefaultPrimaryPath;
    private const string Secondary = AuthorizedKeysFileResolver.DefaultSecondaryPath;

    private static AuthorizedKeyEntry Entry(string file)
    {
        string line = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "ops").PublicKeyOpenSsh.Trim();
        return SshAuthorizedKeysService.ParseLines(line)[0] with { SourceFile = file };
    }

    [Theory]
    [InlineData(Secondary, Primary, AuthorizedKeysFileSource.Default, true)]
    [InlineData(Primary, Secondary, AuthorizedKeysFileSource.Default, false)]
    [InlineData(Primary, Primary, AuthorizedKeysFileSource.Default, true)]
    [InlineData(Secondary, Secondary, AuthorizedKeysFileSource.Default, true)]
    [InlineData(Secondary, "elsewhere", AuthorizedKeysFileSource.Default, false)]
    [InlineData(Secondary, ".SSH/AUTHORIZED_KEYS", AuthorizedKeysFileSource.Default, false)]
    [InlineData(".SSH/AUTHORIZED_KEYS2", Primary, AuthorizedKeysFileSource.Default, false)]
    [InlineData(".ssh/authorized_keys2x", Primary, AuthorizedKeysFileSource.Default, false)]
    [InlineData(Secondary, ".ssh/authorized_keys_old", AuthorizedKeysFileSource.Default, false)]
    [InlineData(Secondary, Primary, AuthorizedKeysFileSource.EffectiveUnsupported, false)]
    [InlineData(Primary, Secondary, AuthorizedKeysFileSource.EffectiveUnsupported, false)]
    [InlineData(Secondary, Secondary, AuthorizedKeysFileSource.EffectiveUnsupported, true)]
    [InlineData(Secondary, Primary, AuthorizedKeysFileSource.Effective, true)]
    [InlineData(Primary, Secondary, AuthorizedKeysFileSource.Effective, true)]
    [InlineData("a", "b", AuthorizedKeysFileSource.Effective, true)]
    public void CountsForLastKey_FollowsTheAsymmetricRule(string target, string other, AuthorizedKeysFileSource source, bool expected)
        => Assert.Equal(expected, AuthorizedKeysScopeRules.CountsForLastKey(target, other, source));

    [Fact]
    public void IsLastKey_OfTheSecondaryFile_FollowsThePrimary()
    {
        var primary = Entry(Primary);
        var secondary = Entry(Secondary);

        Assert.False(AuthorizedKeysScopeRules.IsLastKey([primary, secondary], secondary, AuthorizedKeysFileSource.Default));
        Assert.True(AuthorizedKeysScopeRules.IsLastKey([secondary], secondary, AuthorizedKeysFileSource.Default));
        Assert.True(AuthorizedKeysScopeRules.IsLastKey([primary, secondary], primary, AuthorizedKeysFileSource.Default));
        Assert.True(AuthorizedKeysScopeRules.IsLastKey([primary, secondary], secondary, AuthorizedKeysFileSource.EffectiveUnsupported));
    }

    [Fact]
    public void KeysInScope_FromPerFileCounts_AppliesTheSameRule()
    {
        var counts = new Dictionary<string, int> { [Primary] = 2, [Secondary] = 1 };

        Assert.Equal(3, AuthorizedKeysScopeRules.KeysInScope(counts, 3, Secondary, AuthorizedKeysFileSource.Default));
        Assert.Equal(2, AuthorizedKeysScopeRules.KeysInScope(counts, 3, Primary, AuthorizedKeysFileSource.Default));
        Assert.Equal(1, AuthorizedKeysScopeRules.KeysInScope(counts, 3, Secondary, AuthorizedKeysFileSource.EffectiveUnsupported));
        Assert.Equal(7, AuthorizedKeysScopeRules.KeysInScope(counts, 7, Secondary, AuthorizedKeysFileSource.Effective));
        Assert.Equal(7, AuthorizedKeysScopeRules.KeysInScope(counts, 7, "elsewhere", AuthorizedKeysFileSource.Default));
    }

    [Fact]
    public void KeysInScope_FromPerFileCounts_WithTheSecondaryOnly_CountsTheSecondaryNotTheTotal()
    {
        var counts = new Dictionary<string, int> { [Secondary] = 1 };

        Assert.Equal(1, AuthorizedKeysScopeRules.KeysInScope(counts, 5, Secondary, AuthorizedKeysFileSource.Default));
    }

    [Fact]
    public void TheEntryListAndThePerFileCounts_GiveTheSameCount()
    {
        AuthorizedKeyEntry[] entries = [Entry(Primary), Entry(Primary), Entry(Secondary)];
        var counts = new Dictionary<string, int> { [Primary] = 2, [Secondary] = 1 };

        foreach (AuthorizedKeysFileSource source in new[] { AuthorizedKeysFileSource.Default, AuthorizedKeysFileSource.EffectiveUnsupported })
        {
            foreach (string file in new[] { Primary, Secondary })
            {
                Assert.Equal(
                    AuthorizedKeysScopeRules.KeysInScope(entries, file, source),
                    AuthorizedKeysScopeRules.KeysInScope(counts, entries.Length, file, source));
            }
        }
    }

    [Fact]
    public void OtherFilesInLastKeyScope_FollowsTheSameRuleForEverySource()
    {
        string[] both = [Primary, Secondary];

        Assert.Equal([Primary], SshAuthorizedKeysService.OtherFilesInLastKeyScope(AuthorizedKeysFileSet.Default, Secondary));
        Assert.Null(SshAuthorizedKeysService.OtherFilesInLastKeyScope(AuthorizedKeysFileSet.Default, Primary));
        Assert.Null(SshAuthorizedKeysService.OtherFilesInLastKeyScope(new AuthorizedKeysFileSet(both, AuthorizedKeysFileSource.EffectiveUnsupported), Secondary));
        Assert.Null(SshAuthorizedKeysService.OtherFilesInLastKeyScope(new AuthorizedKeysFileSet(both, AuthorizedKeysFileSource.EffectiveUnsupported), Primary));
        Assert.Equal([Primary], SshAuthorizedKeysService.OtherFilesInLastKeyScope(new AuthorizedKeysFileSet(both, AuthorizedKeysFileSource.Effective), Secondary));
        Assert.Equal([Secondary], SshAuthorizedKeysService.OtherFilesInLastKeyScope(new AuthorizedKeysFileSet(both, AuthorizedKeysFileSource.Effective), Primary));
    }

    [Fact]
    public void TheRemoveCommand_OfThePrimaryFile_IsByteForByteTheHistoricalGuard()
    {
        var pair = SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: "ops");
        string line = pair.PublicKeyOpenSsh.Trim();
        string type = line.Split(' ')[0];
        string blob = line.Split(' ')[1];
        string historical = SshAuthorizedKeysService.BuildRemoveKeyCommand(type, blob, false, line, Primary);

        AuthorizedKeysFileSet[] sets =
        [
            AuthorizedKeysFileSet.Default,
            new AuthorizedKeysFileSet([Primary, Secondary], AuthorizedKeysFileSource.EffectiveUnsupported),
            new AuthorizedKeysFileSet([Primary], AuthorizedKeysFileSource.Effective)
        ];
        foreach (AuthorizedKeysFileSet set in sets)
        {
            Assert.Equal(
                historical,
                SshAuthorizedKeysService.BuildRemoveKeyCommand(
                    type, blob, false, line, Primary, SshAuthorizedKeysService.OtherFilesInLastKeyScope(set, Primary)));
        }
    }

    [Fact]
    public void TheEveryLineOffer_OfTheSecondaryFile_CountsThePrimaryKeys()
    {
        AuthorizedKeyEntry[] fresh = [Entry(Primary), Entry(Secondary), Entry(Secondary)];
        const int LineCount = 2;

        int inScope = AuthorizedKeysScopeRules.KeysInScope(fresh, Secondary, AuthorizedKeysFileSource.Default);

        Assert.Equal(3, inScope);
        Assert.False(inScope - LineCount <= 0);
    }
}
