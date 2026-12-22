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

namespace Heimdall.Core.Tests.Ssh;

/// <summary>Quoted Host patterns must be read as ssh reads them.</summary>
public sealed class OpenSshConfigQuotedHostTests
{
    [Theory]
    [InlineData("Host \"web1\" \"web2\"", "web1,web2")]
    [InlineData("Host 'web1' we\"b2\"", "web1,web2")]
    public void Parse_QuotedHostNames_AreSeparateHosts(string line, string aliases)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse(line + "\n User admin\n");

        Assert.Equal(aliases.Split(','), result.Candidates.Select(c => c.Alias));
    }

    [Theory]
    [InlineData("Host \"web1\" \"web2\"", "web1", true)]
    [InlineData("Host \"*.corp\" \"*.lab\"", "a.lab", true)]
    [InlineData("Host \"*\" \"!bastion\"", "a.lab", true)]
    [InlineData("Host \"*\" \"!bastion\"", "bastion", false)]
    [InlineData("Host 'web*'", "web1", true)]
    public void Parse_JumpHostUnderQuotedPatterns_IsNotLost(string line, string alias, bool jumps)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host {alias}\n{line}\n ProxyJump gw\n");

        Assert.Equal(jumps, result.Candidates.Single(c => c.Alias == alias).RouteNotUnderstood);
    }
}
