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

using Heimdall.Core.Security;

namespace Heimdall.Core.Tests;

/// <summary>
/// What a credential check proved: the cause kept for the detail text is cleaned, and an HTTP
/// answer is a rejection only when it says the credential was refused.
/// </summary>
public class CredCheckResultTests
{
    [Fact]
    public void NotTested_StripsControlCharactersFromTheCause()
    {
        CredCheckResult result = CredCheckResult.NotTested(
            CredCheckNotTestedReason.ConnectFailed, "refused\u001b[31m\r\nnow", stopsPort: true);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal("refused[31mnow", result.Cause);
    }

    [Fact]
    public void NotTested_CutsALongCause()
    {
        CredCheckResult result = CredCheckResult.NotTested(
            CredCheckNotTestedReason.ConnectFailed, new string('x', CredCheckResult.MaxCauseLength * 3), stopsPort: true);

        Assert.Equal(CredCheckResult.MaxCauseLength, result.Cause!.Length);
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\n", CredCheckOutcome.Accepted)]
    [InlineData("HTTP/1.0 302 Found\r\n", CredCheckOutcome.Accepted)]
    [InlineData("HTTP/1.1 401 Unauthorized\r\n", CredCheckOutcome.Rejected)]
    [InlineData("HTTP/1.1 403 Forbidden\r\n", CredCheckOutcome.Rejected)]
    [InlineData("HTTP/1.1 407 Proxy Authentication Required\r\n", CredCheckOutcome.Rejected)]
    [InlineData("HTTP/1.1 400 Bad Request\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 404 Not Found\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 408 Request Timeout\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 429 Too Many Requests\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 500 Internal Server Error\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 502 Bad Gateway\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 503 Service Unavailable\r\n", CredCheckOutcome.NotTested)]
    [InlineData("HTTP/1.1 504 Gateway Timeout\r\n", CredCheckOutcome.NotTested)]
    [InlineData("", CredCheckOutcome.NotTested)]
    [InlineData("SSH-2.0-OpenSSH_9.6\r\n", CredCheckOutcome.NotTested)]
    public void ClassifyHttpReply_ReadsOnlyARefusalAsARejection(string reply, CredCheckOutcome expected)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyHttpReply(reply);

        Assert.Equal(expected, result.Outcome);
        Assert.False(result.StopsPort);
    }

    [Fact]
    public void ClassifyHttpReply_Null_IsNotTested()
    {
        Assert.Equal(CredCheckOutcome.NotTested, DefaultCredentialEngine.ClassifyHttpReply(null).Outcome);
    }
}
