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

/// <summary>The jump host forms OpenSSH accepts besides <c>[user@]host[:port]</c>.</summary>
public sealed class OpenSshConfigProxyJumpFormsTests
{
    [Theory]
    [InlineData("ssh://ops@jump:2222", "ops", "jump", 2222)]
    [InlineData("ssh://jump", null, "jump", 22)]
    [InlineData("ssh://ops@jump/", "ops", "jump", 22)]
    [InlineData("[2001:db8::1]:22", null, "2001:db8::1", 22)]
    [InlineData("ops@[2001:db8::1]", "ops", "2001:db8::1", 22)]
    [InlineData("ssh://ops@[2001:db8::1]:2200", "ops", "2001:db8::1", 2200)]
    public void Parse_ProxyJumpUriAndBracketedForms_AreRead(string proxyJump, string? user, string host, int port)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  ProxyJump {proxyJump}\n");

        OpenSshProxyJumpHop hop = Assert.Single(Assert.Single(result.Candidates).ProxyJumpChain);
        Assert.Equal(user, hop.User);
        Assert.Equal(host, hop.HostName);
        Assert.Equal(port, hop.Port);
    }

    [Theory]
    [InlineData("ssh://")]
    [InlineData("ssh://ops@")]
    [InlineData("ssh://ops@jump:notaport")]
    [InlineData("ssh://ops@jump/path")]
    [InlineData("ssh://ops;fingerprint=x@jump")]
    [InlineData("http://jump")]
    [InlineData("ops@jump/path")]
    [InlineData("[2001:db8::1")]
    [InlineData("[2001:db8::1]22")]
    [InlineData("[jump]:22")]
    [InlineData("2001:db8::1")]
    public void Parse_ProxyJumpThatCannotBeRead_IsReportedAndGivesNoHop(string proxyJump)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  ProxyJump {proxyJump}\n");

        Assert.Empty(Assert.Single(result.Candidates).ProxyJumpChain);
        Assert.Contains(result.Diagnostics, d => d.Code == OpenSshDiagnosticCode.ProxyJumpUnrecognizedSyntax);
    }
}
