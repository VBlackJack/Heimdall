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
/// A VNC security type the check cannot answer (TLS, VeNCrypt, ARD, ...) is a password the scanner
/// never sends, and only a refusal of a request with no credential says an HTTP port asks for one.
/// </summary>
public class DefaultCredentialLabelReadingTests
{
    [Theory]
    [InlineData(new byte[] { 1, 18 }, 8)]
    [InlineData(new byte[] { 1, 19 }, 8)]
    [InlineData(new byte[] { 2, 18, 19 }, 7)]
    [InlineData(new byte[] { 1, 30 }, 7)]
    [InlineData(new byte[] { 0, 0, 0, 30 }, 3)]
    [InlineData(new byte[] { 0, 0, 0, 18 }, 3)]
    public void AVncServerThatOffersNeitherNoneNorVncAuthentication_IsNotTested_AndStopsThePort(byte[] reply, int minor)
    {
        CredCheckResult result = DefaultCredentialEngine.ClassifyVncHandshake(reply, reply.Length, minor, stopsPort: false);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.PasswordNotSent, result.Reason);
        Assert.True(result.StopsPort);
    }

    [Fact]
    public void AVncRefusedConnectionOnRfb33_IsStillAnUnexpectedReply()
    {
        byte[] reply = [0, 0, 0, 0];

        CredCheckResult result = DefaultCredentialEngine.ClassifyVncHandshake(reply, reply.Length, 3, stopsPort: true);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.UnexpectedReply, result.Reason);
    }

    [Theory]
    [InlineData("HTTP/1.1 401 Unauthorized\r\n", true)]
    [InlineData("HTTP/1.1 403 Forbidden\r\n", true)]
    [InlineData("HTTP/1.1 407 Proxy Authentication Required\r\n", true)]
    [InlineData("HTTP/1.1 200 OK\r\n", false)]
    [InlineData("HTTP/1.1 302 Found\r\nLocation: /login\r\n", false)]
    [InlineData("HTTP/1.1 404 Not Found\r\n", false)]
    [InlineData("HTTP/1.1 500 Internal Server Error\r\n", false)]
    [InlineData("SSH-2.0-OpenSSH_9.6 401 ok\r\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyARefusalOfARequestWithNoCredential_SaysThePortAsksForOne(string? reply, bool expected)
    {
        Assert.Equal(expected, DefaultCredentialEngine.IsHttpUnauthenticatedRefusal(reply));
    }
}
