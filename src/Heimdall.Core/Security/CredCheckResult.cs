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

using Heimdall.Core.Discovery;

namespace Heimdall.Core.Security;

/// <summary>What one credential check proved about one credential pair.</summary>
public enum CredCheckOutcome
{
    /// <summary>The service accepted the credential.</summary>
    Accepted,

    /// <summary>The service answered and refused the credential.</summary>
    Rejected,

    /// <summary>
    /// The check could not reach a verdict on the credential (no connection, no answer, an answer
    /// that is not the service's): the credential was not tested.
    /// </summary>
    NotTested
}

/// <summary>Why a check ended <see cref="CredCheckOutcome.NotTested"/>.</summary>
public enum CredCheckNotTestedReason
{
    /// <summary>The check reached a verdict, so there is no reason.</summary>
    None,

    /// <summary>The connection could not be made (refused, unreachable, DNS, TLS, no greeting).</summary>
    ConnectFailed,

    /// <summary>The service did not answer within the connect timeout.</summary>
    TimedOut,

    /// <summary>The connection was lost after a credential had been sent.</summary>
    ConnectionLost,

    /// <summary>The service answered with something that is not a reply of this service.</summary>
    UnexpectedReply,

    /// <summary>The check failed for a reason this scanner does not know.</summary>
    Unexpected,

    /// <summary>
    /// An SNMP agent stayed silent: it ignores a wrong community the same way it ignores a
    /// request nobody listens to, so silence alone proves nothing about the community.
    /// </summary>
    SnmpNoReply,

    /// <summary>The server does not offer the authentication method the check uses (SSH without password).</summary>
    AuthMethodNotOffered,

    /// <summary>
    /// The server asked for a password and the check does not send one (PostgreSQL password
    /// request, VNC authentication): nothing was tested about the credential.
    /// </summary>
    PasswordNotSent,

    /// <summary>
    /// The service answers a request that carries no credential as it answers one that does, so
    /// no credential is needed and none was tested (HTTP).
    /// </summary>
    NoAuthenticationRequired,

    /// <summary>
    /// The gateway has no nc, or cannot run it, so the exchange with the service never took place
    /// and nothing was tested.
    /// </summary>
    GatewayToolMissing
}

/// <summary>
/// The verdict of one credential check, before it is mapped to a <see cref="CredTestStatus"/>.
/// </summary>
/// <param name="Outcome">Accepted, rejected or not tested.</param>
/// <param name="Reason">Why the check was not tested; <see cref="CredCheckNotTestedReason.None"/> otherwise.</param>
/// <param name="Cause">A short, cleaned description of the failure for the detail text, if any.</param>
/// <param name="StopsPort">
/// True only for a failure before any credential was sent (connect, DNS, connect timeout, TLS
/// handshake, greeting, SSH host key exchange): the other credentials of the port would fail the same way.
/// </param>
public readonly record struct CredCheckResult(
    CredCheckOutcome Outcome,
    CredCheckNotTestedReason Reason,
    string? Cause,
    bool StopsPort)
{
    /// <summary>The longest cause kept: a reply or message chosen by the scanned host must stay short.</summary>
    public const int MaxCauseLength = 120;

    /// <summary>The service accepted the credential.</summary>
    public static CredCheckResult Accepted { get; } = new(CredCheckOutcome.Accepted, CredCheckNotTestedReason.None, null, false);

    /// <summary>The service refused the credential.</summary>
    public static CredCheckResult Rejected { get; } = new(CredCheckOutcome.Rejected, CredCheckNotTestedReason.None, null, false);

    /// <summary>
    /// A check that reached no verdict. The cause is stripped of control characters and cut to
    /// <see cref="MaxCauseLength"/>.
    /// </summary>
    /// <param name="reason">Why the credential was not tested.</param>
    /// <param name="cause">A description of the failure, or null.</param>
    /// <param name="stopsPort">Whether the failure came before any credential was sent.</param>
    public static CredCheckResult NotTested(CredCheckNotTestedReason reason, string? cause, bool stopsPort)
        => new(CredCheckOutcome.NotTested, reason, ReplyText.Clean(cause, MaxCauseLength), stopsPort);
}
