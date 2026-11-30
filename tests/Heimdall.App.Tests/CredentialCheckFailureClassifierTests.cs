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

using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;
using Heimdall.App.Services;
using Heimdall.Core.Security;
using Renci.SshNet.Common;
using SshDisconnectReason = Renci.SshNet.Messages.Transport.DisconnectReason;

namespace Heimdall.App.Tests;

/// <summary>
/// A connection that failed is never a rejected credential, and only a failure before any
/// credential was sent stops the port.
/// </summary>
public class CredentialCheckFailureClassifierTests
{
    [Theory]
    [InlineData(SocketError.ConnectionRefused)]
    [InlineData(SocketError.HostNotFound)]
    [InlineData(SocketError.HostUnreachable)]
    [InlineData(SocketError.NetworkUnreachable)]
    public void ASocketFailureBeforeAnyCredential_IsNotTested_AndStopsThePort(SocketError error)
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(new SocketException((int)error), beforeCredential: true);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.ConnectFailed, result.Reason);
        Assert.True(result.StopsPort);
        Assert.Equal(error.ToString(), result.Cause);
    }

    [Fact]
    public void AnIoFailureAfterTheCredential_IsConnectionLost_AndDoesNotStopThePort()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(new IOException("reset"), beforeCredential: false);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
        Assert.Equal(CredCheckNotTestedReason.ConnectionLost, result.Reason);
        Assert.False(result.StopsPort);
    }

    [Fact]
    public void ATlsFailure_IsNotTested_AndStopsThePort()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new IOException("handshake", new AuthenticationException("bad certificate")), beforeCredential: true);

        Assert.Equal(CredCheckNotTestedReason.ConnectFailed, result.Reason);
        Assert.True(result.StopsPort);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASshTimeout_StopsThePortOnlyBeforeTheHostKey(bool beforeCredential)
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SshOperationTimeoutException("Socket read operation has timed out."), beforeCredential);

        Assert.Equal(CredCheckNotTestedReason.TimedOut, result.Reason);
        Assert.Equal(beforeCredential, result.StopsPort);
    }

    [Fact]
    public void ACancellationThatTheCallerDidNotRequest_IsATimeout()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(new OperationCanceledException(), beforeCredential: true);

        Assert.Equal(CredCheckNotTestedReason.TimedOut, result.Reason);
        Assert.True(result.StopsPort);
    }

    [Fact]
    public void AnAbortedSocketWithoutACallerCancel_IsATimeout()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SocketException((int)SocketError.OperationAborted), beforeCredential: true);

        Assert.Equal(CredCheckNotTestedReason.TimedOut, result.Reason);
    }

    [Theory]
    [InlineData("Permission denied (password).")]
    [InlineData("No suitable authentication method found to complete authentication (publickey).")]
    public void ARefusedLogin_IsARejection(string message)
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SshAuthenticationException(message), beforeCredential: false);

        Assert.Equal(CredCheckOutcome.Rejected, result.Outcome);
    }

    [Theory]
    [InlineData(SshDisconnectReason.NoMoreAuthenticationMethodsAvailable, "no more methods")]
    [InlineData(SshDisconnectReason.IllegalUserName, "illegal user")]
    [InlineData(SshDisconnectReason.ProtocolError, "Too many authentication failures for root")]
    [InlineData(SshDisconnectReason.None, "Too many authentication failures")]
    public void ADisconnectThatAnswersTheLogin_IsARejection(SshDisconnectReason reason, string message)
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SshConnectionException(message, reason), beforeCredential: false);

        Assert.Equal(CredCheckOutcome.Rejected, result.Outcome);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AConnectionLost_StopsThePortOnlyBeforeTheHostKey(bool beforeCredential, bool stops)
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SshConnectionException("lost", SshDisconnectReason.ConnectionLost), beforeCredential);

        Assert.Equal(CredCheckNotTestedReason.ConnectionLost, result.Reason);
        Assert.Equal(stops, result.StopsPort);
        Assert.Equal(nameof(SshDisconnectReason.ConnectionLost), result.Cause);
    }

    [Fact]
    public void AProtocolErrorThatIsNotTheLoginLimit_IsNotARejection()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new SshConnectionException("bad packet", SshDisconnectReason.ProtocolError), beforeCredential: false);

        Assert.Equal(CredCheckOutcome.NotTested, result.Outcome);
    }

    [Fact]
    public void AnUnknownException_IsUnexpected_AndDoesNotStopThePort()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(new NullReferenceException(), beforeCredential: true);

        Assert.Equal(CredCheckNotTestedReason.Unexpected, result.Reason);
        Assert.False(result.StopsPort);
    }

    [Fact]
    public void TheCause_NeverCarriesAnExceptionMessage()
    {
        CredCheckResult result = CredentialCheckFailureClassifier.Classify(
            new IOException("cmd --password='secret'"), beforeCredential: true);

        Assert.DoesNotContain("secret", result.Cause, StringComparison.Ordinal);
    }
}
