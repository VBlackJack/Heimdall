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

public sealed class OpenSshConfigParserCommentTests
{
    [Fact]
    public void Parse_HashInsideAValue_IsKept()
    {
        OpenSshImportCandidate candidate = Assert.Single(OpenSshConfigParser.Parse(
            "Host web\n  HostName h\n  User a#b\n  IdentityFile C:/keys/k#1\n").Candidates);

        Assert.Equal("a#b", candidate.User);
        Assert.Equal("C:/keys/k#1", candidate.IdentityFile);
    }

    [Theory]
    [InlineData("Port 2222 # note")]
    [InlineData("Port 2222\t# note")]
    [InlineData("Port=2222 #note")]
    public void Parse_HashAfterWhiteSpace_StartsAComment(string line)
    {
        OpenSshParseResult result = OpenSshConfigParser.Parse($"Host web\n  # whole line\n#another\n  {line}\n");

        Assert.Equal(2222, Assert.Single(result.Candidates).Port);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code != OpenSshDiagnosticCode.HostNameFallbackToAlias);
    }

    [Fact]
    public void Parse_HashInsideQuotes_IsKept()
    {
        OpenSshImportCandidate candidate = Assert.Single(OpenSshConfigParser.Parse(
            "Host web\n  IdentityFile \"C:/my keys/k #1\"\n").Candidates);

        Assert.Equal("C:/my keys/k #1", candidate.IdentityFile);
    }
}
