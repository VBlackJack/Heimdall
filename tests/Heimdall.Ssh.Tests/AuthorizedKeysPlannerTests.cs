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

public sealed class AuthorizedKeysPlannerTests
{
    private static string NewKeyLine(string comment)
        => SshKeyPairGenerator.Generate(SshKeyAlgorithm.Ed25519, comment: comment).PublicKeyOpenSsh.Trim();

    private static AuthorizedKeyEntry Entry(string line, string file = ".ssh/authorized_keys")
        => SshAuthorizedKeysService.ParseLines(line)[0] with { SourceFile = file };

    [Fact]
    public void Classify_AKeyThatIsNotThereIsAbsent()
    {
        string wanted = NewKeyLine("wanted");
        var others = new[] { Entry(NewKeyLine("other")) };

        Assert.Equal(AuthorizedKeysAddClassification.Absent, AuthorizedKeysAddPlanner.Classify(others, wanted, "restrict"));
        Assert.Equal(AuthorizedKeysAddClassification.Absent, AuthorizedKeysAddPlanner.Classify([], wanted, string.Empty));
    }

    [Fact]
    public void Classify_TheSameKeyWithTheSameOptionsIsAlreadyPresent()
    {
        string wanted = NewKeyLine("wanted");
        var entries = new[] { Entry("restrict,no-pty " + wanted) };

        Assert.Equal(
            AuthorizedKeysAddClassification.AlreadyPresent,
            AuthorizedKeysAddPlanner.Classify(entries, wanted, "restrict,no-pty"));
    }

    [Fact]
    public void Classify_AnUnrestrictedLineWhenRestrictionsAreRequestedOffersTheReplacement()
    {
        string wanted = NewKeyLine("wanted");
        var entries = new[] { Entry(wanted) };

        Assert.Equal(
            AuthorizedKeysAddClassification.PresentWithOtherOptions,
            AuthorizedKeysAddPlanner.Classify(entries, wanted, "restrict"));
    }

    [Fact]
    public void Classify_AnUnrestrictedRequestNeverOffersToLoosenAnExistingLine()
    {
        string wanted = NewKeyLine("wanted");
        var entries = new[] { Entry("restrict " + wanted) };

        Assert.Equal(AuthorizedKeysAddClassification.AlreadyPresent, AuthorizedKeysAddPlanner.Classify(entries, wanted, string.Empty));
        Assert.Equal(AuthorizedKeysAddClassification.AlreadyPresent, AuthorizedKeysAddPlanner.Classify(entries, wanted, null));
    }

    [Fact]
    public void Classify_IsAlreadyPresentOnlyWhenEveryLineWithTheKeyHasTheRequestedOptions()
    {
        string wanted = NewKeyLine("wanted");
        var entries = new[]
        {
            Entry("restrict " + wanted),
            Entry(wanted, ".ssh/authorized_keys2")
        };

        // One compliant line does not hide an unrestricted duplicate in another file.
        Assert.Equal(
            AuthorizedKeysAddClassification.PresentWithOtherOptions,
            AuthorizedKeysAddPlanner.Classify(entries, wanted, "restrict"));
    }

    [Fact]
    public void KeysInScope_CountsEveryFileOnlyForAnEffectiveConfiguration()
    {
        var entries = new[]
        {
            Entry(NewKeyLine("a")),
            Entry(NewKeyLine("b"), ".ssh/authorized_keys2"),
            Entry(NewKeyLine("c"), ".ssh/authorized_keys2")
        };

        Assert.Equal(3, AuthorizedKeysScopeRules.KeysInScope(entries, ".ssh/authorized_keys", AuthorizedKeysFileSource.Effective));
        Assert.Equal(1, AuthorizedKeysScopeRules.KeysInScope(entries, ".ssh/authorized_keys", AuthorizedKeysFileSource.Default));
        Assert.Equal(2, AuthorizedKeysScopeRules.KeysInScope(entries, ".ssh/authorized_keys2", AuthorizedKeysFileSource.EffectiveUnsupported));
    }

    [Fact]
    public void IsLastKey_FollowsTheSameRule()
    {
        var first = Entry(NewKeyLine("a"));
        var second = Entry(NewKeyLine("b"), ".ssh/authorized_keys2");
        IReadOnlyList<AuthorizedKeyEntry> entries = [first, second];

        Assert.False(AuthorizedKeysScopeRules.IsLastKey(entries, first, AuthorizedKeysFileSource.Effective));
        Assert.True(AuthorizedKeysScopeRules.IsLastKey(entries, first, AuthorizedKeysFileSource.Default));
    }

    [Fact]
    public void IdentityRemovalOffer_AppliesOnlyToAKeyNotFoundOnALineWithAnInvalidUtf8Character()
    {
        string line = NewKeyLine("x");
        var broken = Entry(line + " caf\uFFFD");
        var twin = Entry("from=\"10.0.0.1\" " + line);
        var notFound = new SshAuthorizedKeysMutationResult(
            false, ErrorMessage: "gone", ErrorCode: SshAuthorizedKeysErrorCode.KeyNotFound);

        Assert.Equal(2, AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(notFound, broken, [broken, twin]));
    }

    [Fact]
    public void IdentityRemovalOffer_IsNeverMadeWithoutTheInvalidCharacterTheKeyOrTheKeyNotFoundOutcome()
    {
        string line = NewKeyLine("x");
        var plain = Entry(line);
        var broken = Entry(line + " caf\uFFFD");
        var notFound = new SshAuthorizedKeysMutationResult(
            false, ErrorMessage: "gone", ErrorCode: SshAuthorizedKeysErrorCode.KeyNotFound);
        var lastKey = new SshAuthorizedKeysMutationResult(
            false, ErrorMessage: "last", ErrorCode: SshAuthorizedKeysErrorCode.LastKeyProtected);

        // A plain line that simply was not found: no offer.
        Assert.Equal(0, AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(notFound, plain, [plain]));

        // Another failure: no offer.
        Assert.Equal(0, AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(lastKey, broken, [broken]));

        // The key is gone from the fresh list: nothing to remove.
        Assert.Equal(0, AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(notFound, broken, []));

        // The key is only in another file now.
        Assert.Equal(
            0,
            AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(notFound, broken, [Entry(line, ".ssh/authorized_keys2")]));

        // No fresh list at all.
        Assert.Equal(0, AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(notFound, broken, null));

        // A success is never an offer.
        Assert.Equal(
            0,
            AuthorizedKeysScopeRules.CountLinesForIdentityRemovalOffer(new SshAuthorizedKeysMutationResult(true), broken, [broken]));
    }
}
