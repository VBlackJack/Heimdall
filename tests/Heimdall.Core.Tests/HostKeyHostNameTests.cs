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

namespace Heimdall.Core.Tests;

/// <summary>
/// Pins the canonical form of a host name used by host key lookups: the rules that make two
/// spellings one host, and the ones that must keep two different names apart.
/// </summary>
public sealed class HostKeyHostNameTests
{
    private const string HashedToken = "|1|AbCdEfGh0123456789+/AbCdEfG=|ZyXwVuTsRqPoNmLkJiHgFeDcBa0=";

    [Theory]
    [InlineData("WEB01.Corp", "web01.corp")]
    [InlineData("web01.corp.", "web01.corp")]
    [InlineData("WEB01.CORP.", "web01.corp")]
    [InlineData("  web01.corp\t", "web01.corp")]
    public void Canonicalize_DnsName_IsLowercasedAndLosesItsTrailingDot(string host, string expected)
    {
        Assert.Equal(expected, HostKeyHostName.Canonicalize(host));
    }

    [Fact]
    public void Canonicalize_OnlyAsciiLettersAreFolded_SoAnotherScriptNeverCollidesWithAnAsciiName()
    {
        // U+212A (Kelvin sign) lowercases to an ASCII k under the invariant culture: a lookalike
        // name must not become the ASCII one.
        string lookalike = "Keep.corp";

        Assert.NotEqual("keep.corp", HostKeyHostName.Canonicalize(lookalike));
        Assert.Equal(lookalike, HostKeyHostName.Canonicalize(lookalike));
    }

    [Fact]
    public void Canonicalize_StripsExactlyOneTrailingDot_AndLeavesADoubleDotAlone()
    {
        Assert.Equal("a.corp..", HostKeyHostName.Canonicalize("a.corp.."));
        Assert.NotEqual(HostKeyHostName.Canonicalize("a.corp"), HostKeyHostName.Canonicalize("a.corp.."));
        Assert.Equal(".", HostKeyHostName.Canonicalize("."));
    }

    [Theory]
    [InlineData("010.0.0.1")]
    [InlineData("0x0a.0.0.1")]
    [InlineData("10.1")]
    [InlineData("167772161")]
    public void Canonicalize_NonStrictIPv4Spellings_AreOpaqueNamesNeverFoldedToAnAddress(string spelling)
    {
        // 010.0.0.1 is 8.0.0.1 to an octal parser and 10.0.0.1 to a lenient one: neither. Only a
        // strict dotted quad is an address, and it is kept as written.
        Assert.Equal("10.0.0.1", HostKeyHostName.Canonicalize("10.0.0.1"));
        Assert.Equal(spelling, HostKeyHostName.Canonicalize(spelling));
        Assert.NotEqual("10.0.0.1", HostKeyHostName.Canonicalize(spelling));
        Assert.NotEqual("8.0.0.1", HostKeyHostName.Canonicalize(spelling));
    }

    [Theory]
    [InlineData("0:0:0:0:0:0:0:1", "::1")]
    [InlineData("::1", "::1")]
    [InlineData("2001:DB8:0:0:0:0:0:1", "2001:db8::1")]
    [InlineData("2001:0db8::0001", "2001:db8::1")]
    [InlineData("FE80::ABCD", "fe80::abcd")]
    public void Canonicalize_IPv6_IsLowercaseAndCompressed(string spelling, string expected)
    {
        Assert.Equal(expected, HostKeyHostName.Canonicalize(spelling));
    }

    [Fact]
    public void Canonicalize_IPv4MappedIPv6_FoldsToTheDottedAddress()
    {
        Assert.Equal("10.0.0.1", HostKeyHostName.Canonicalize("::ffff:10.0.0.1"));
        Assert.Equal("10.0.0.1", HostKeyHostName.Canonicalize("[::FFFF:10.0.0.1]"));
    }

    [Fact]
    public void Canonicalize_AZoneId_IsKeptSoTwoScopesStayTwoHosts()
    {
        string scope3 = HostKeyHostName.Canonicalize("FE80::1%3");
        string scope4 = HostKeyHostName.Canonicalize("fe80::1%4");

        Assert.Equal("fe80::1%3", scope3);
        Assert.NotEqual(scope3, scope4);
        Assert.NotEqual(HostKeyHostName.Canonicalize("fe80::1"), scope3);
    }

    [Fact]
    public void Canonicalize_BracketsAroundAnIPv6Literal_AreStripped_AndOnlyThere()
    {
        Assert.Equal("::1", HostKeyHostName.Canonicalize("[::1]"));
        Assert.Equal("[web01]", HostKeyHostName.Canonicalize("[WEB01]"));
        Assert.Equal(
            HostKeyHostName.CanonicalKey("::1", 2222),
            HostKeyHostName.CanonicalKeyOfStored("[::1]:2222"));
    }

    [Fact]
    public void Canonicalize_AHashedToken_IsReturnedVerbatim()
    {
        Assert.Equal(HashedToken, HostKeyHostName.Canonicalize(HashedToken));
        Assert.Equal($"{HashedToken}:22", HostKeyHostName.CanonicalKeyOfStored($"{HashedToken}:22"));
    }

    [Fact]
    public void CanonicalKey_UsesTheCanonicalHostAndTheParsedPort()
    {
        Assert.Equal("web01.corp:22", HostKeyHostName.CanonicalKey("WEB01.corp.", 22));
        Assert.Equal("[::1]:2222", HostKeyHostName.CanonicalKey("0:0:0:0:0:0:0:1", 2222));
        Assert.Equal(
            HostKeyHostName.CanonicalKey("web01.corp", 22),
            HostKeyHostName.CanonicalKeyOfStored("WEB01.CORP.:022"));
    }

    [Fact]
    public void CanonicalKeyOfStored_AKeyThatCannotBeParsed_IsReturnedVerbatim()
    {
        Assert.Equal("not-a-key", HostKeyHostName.CanonicalKeyOfStored("not-a-key"));
    }

    [Fact]
    public void MatchSpellings_ListsTheAsWrittenLowercaseCanonicalAndDottedForms()
    {
        IReadOnlyList<string> spellings = HostKeyHostName.MatchSpellings("WEB01.Corp.");

        Assert.Equal("WEB01.Corp.", spellings[0]);
        Assert.Contains("web01.corp.", spellings);
        Assert.Contains("web01.corp", spellings);
        Assert.Equal(spellings.Count, spellings.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void MatchSpellings_AnIPv4Address_AlsoOffersItsMappedForm_AndAHashedTokenOnlyItself()
    {
        Assert.Contains("::ffff:10.0.0.1", HostKeyHostName.MatchSpellings("10.0.0.1"));
        Assert.Equal([HashedToken], HostKeyHostName.MatchSpellings(HashedToken));
    }

    [Fact]
    public void CanonicalizePatternList_CanonicalizesPlainTokens_AndKeepsNegationWildcardsHashesAndPorts()
    {
        string list = $"WEB01.corp.,!Other.CORP,*.lab.corp,[0:0:0:0:0:0:0:1]:2222,{HashedToken}";

        Assert.Equal(
            $"web01.corp,!other.corp,*.lab.corp,[::1]:2222,{HashedToken}",
            HostKeyHostName.CanonicalizePatternList(list));
    }
}
