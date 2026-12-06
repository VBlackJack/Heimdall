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
using Heimdall.Core.Logging;
using Heimdall.Core.Security;
using Heimdall.Ssh;
using Renci.SshNet.Common;
using SshDisconnectReason = Renci.SshNet.Messages.Transport.DisconnectReason;

namespace Heimdall.App.Services;

/// <summary>
/// Reads the exception a default-credential check ended with and says whether it proves a
/// credential was refused or only that the service could not be tested. A connection that failed
/// is never a rejection.
/// </summary>
/// <remarks>
/// The caller passes whether the failure came before any credential was sent: only such a failure
/// stops the port, since the other credentials of the port would fail the same way. A caller that
/// cancelled the scan never reaches this class; it rethrows.
/// </remarks>
internal static class CredentialCheckFailureClassifier
{
    private const int MaxChainDepth = 8;

    /// <summary>The start of the SSH.NET message for a server that offers no method the client can use.</summary>
    private const string NoSuitableMethodText = "No suitable authentication method";

    /// <summary>The verdict for <paramref name="exception"/>, read along its inner-exception chain.</summary>
    /// <param name="exception">What the check threw; it is not a cancellation requested by the caller.</param>
    /// <param name="beforeCredential">True when no credential had been sent yet (for SSH: no host key received yet).</param>
    internal static CredCheckResult Classify(Exception exception, bool beforeCredential)
    {
        ArgumentNullException.ThrowIfNull(exception);
        List<Exception> chain = Chain(exception);

        SshAuthenticationException? authentication = chain.OfType<SshAuthenticationException>().FirstOrDefault();
        if (authentication is not null)
        {
            // SSH.NET says this only when none of the server's methods is one the check can use:
            // the password was never tried, so it was neither accepted nor refused.
            return authentication.Message.Contains(NoSuitableMethodText, StringComparison.OrdinalIgnoreCase)
                ? CredCheckResult.NotTested(CredCheckNotTestedReason.AuthMethodNotOffered, null, stopsPort: false)
                : CredCheckResult.Rejected;
        }

        SshConnectionException? disconnect = chain
            .OfType<SshConnectionException>()
            .FirstOrDefault(static candidate => candidate.InnerException is not SocketException);
        if (disconnect is not null)
        {
            return ClassifyDisconnect(disconnect, beforeCredential);
        }

        if (chain.Exists(IsTimeout))
        {
            return CredCheckResult.NotTested(CredCheckNotTestedReason.TimedOut, null, beforeCredential);
        }

        SocketException? socket = chain.OfType<SocketException>().FirstOrDefault();
        if (socket is not null)
        {
            return Unreachable(socket.SocketErrorCode.ToString(), beforeCredential);
        }

        Exception? transport = chain.Find(static candidate =>
            candidate is IOException or AuthenticationException or SshException);
        if (transport is not null)
        {
            // Never the message: a library message can carry the command line, and with it the credential.
            return Unreachable(transport.GetType().Name, beforeCredential);
        }

        FileLogger.Warn($"Default credential check failed unexpectedly: {exception.GetType().Name}");
        return CredCheckResult.NotTested(CredCheckNotTestedReason.Unexpected, null, stopsPort: false);
    }

    private static CredCheckResult ClassifyDisconnect(SshConnectionException exception, bool beforeCredential)
    {
        SshDisconnectReason reason = exception.DisconnectReason;
        if (reason is SshDisconnectReason.NoMoreAuthenticationMethodsAvailable or SshDisconnectReason.IllegalUserName)
        {
            return CredCheckResult.Rejected;
        }

        string message = exception.Message;
        if (reason is SshDisconnectReason.ProtocolError or SshDisconnectReason.None
            && message.Contains(FailureClassifier.TooManyAuthFailuresText, StringComparison.OrdinalIgnoreCase))
        {
            return CredCheckResult.Rejected;
        }

        return CredCheckResult.NotTested(
            CredCheckNotTestedReason.ConnectionLost,
            reason.ToString(),
            beforeCredential);
    }

    private static bool IsTimeout(Exception candidate) => candidate switch
    {
        SshOperationTimeoutException => true,
        TimeoutException => true,
        OperationCanceledException => true,
        SocketException socket => socket.SocketErrorCode is SocketError.TimedOut or SocketError.OperationAborted,
        _ => false,
    };

    private static CredCheckResult Unreachable(string cause, bool beforeCredential) => CredCheckResult.NotTested(
        beforeCredential ? CredCheckNotTestedReason.ConnectFailed : CredCheckNotTestedReason.ConnectionLost,
        cause,
        beforeCredential);

    private static List<Exception> Chain(Exception exception)
    {
        var chain = new List<Exception>();
        for (Exception? current = exception; current is not null && chain.Count < MaxChainDepth; current = current.InnerException)
        {
            if (current is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
            {
                chain.Add(current);
                chain.AddRange(aggregate.InnerExceptions.SelectMany(Chain));
                return chain;
            }

            chain.Add(current);
        }

        return chain;
    }
}
