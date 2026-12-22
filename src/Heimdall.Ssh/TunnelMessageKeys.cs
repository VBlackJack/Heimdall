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

namespace Heimdall.Ssh;

/// <summary>
/// Locale keys of the tunnel failure sentences this layer composes itself. The text
/// lives in the application's locale catalogues and is formatted there; the tunnel
/// manager and the plink runner only name the sentence and supply its arguments.
/// </summary>
public static class TunnelMessageKeys
{
    /// <summary>The requested local port is already tracked by an open tunnel; {0} is the port.</summary>
    public const string MessageKeyLocalPortInUse = "ErrorTunnelLocalPortInUse";

    /// <summary>The local port was claimed by a concurrent registration.</summary>
    public const string MessageKeyLocalPortClaimedConcurrently = "ErrorTunnelPortConcurrent";

    /// <summary>The tunnel manager was disposed before the tunnel could be registered.</summary>
    public const string MessageKeyManagerDisposed = "ErrorTunnelManagerDisposed";

    /// <summary>The SSH agent did not answer the signing request in time.</summary>
    public const string MessageKeyAgentNotAnswering = "ErrorSshAgentSignTimeout";

    /// <summary>No agent holds the key a gateway names; {0} is the sanitised fingerprint.</summary>
    public const string MessageKeyGatewayAgentKeyNotLoaded = "ErrorSshGatewayAgentKeyNotLoaded";

    /// <summary>Establishment of a single-hop tunnel was cancelled.</summary>
    public const string MessageKeyEstablishmentCancelled = "ErrorTunnelEstablishmentCancelled";

    /// <summary>Establishment of a chained tunnel was cancelled.</summary>
    public const string MessageKeyChainedEstablishmentCancelled = "ErrorTunnelChainedEstablishmentCancelled";

    /// <summary>A chained open was requested with no gateway at all.</summary>
    public const string MessageKeyGatewayChainEmpty = "ErrorTunnelGatewayChainEmpty";

    /// <summary>The plink process could not be started; {0} is the underlying error.</summary>
    public const string MessageKeyPlinkProcessStartFailed = "ErrorPlinkProcessStartFailed";

    /// <summary>The configured plink executable does not exist; {0} is the path.</summary>
    public const string MessageKeyPlinkExecutableNotFound = "ErrorPlinkExecutableNotFound";

    /// <summary>Plink exited before it opened the tunnel; arguments: exit code, its last stderr line.</summary>
    public const string MessageKeyPlinkExitedEarly = "ErrorPlinkExitedBeforeTunnel";

    /// <summary>The gateway host handed to plink was rejected by input validation; no value is carried.</summary>
    public const string MessageKeyPlinkInvalidGatewayHost = "ErrorInvalidHost";

    /// <summary>The SSH username handed to plink was rejected by input validation; no value is carried.</summary>
    public const string MessageKeyPlinkInvalidUsername = "ErrorInvalidSshUsername";

    /// <summary>The remote host handed to plink was rejected by input validation; no value is carried.</summary>
    public const string MessageKeyPlinkInvalidRemoteHost = "ErrorInvalidTargetHost";

    /// <summary>A port handed to plink was out of range; no value is carried.</summary>
    public const string MessageKeyPlinkInvalidPort = "ErrorInvalidTargetPort";

    /// <summary>The key path handed to plink was malformed or relative; no value is carried.</summary>
    public const string MessageKeyPlinkInvalidKeyPath = "ErrorPlinkInvalidKeyPath";

    /// <summary>The key file handed to plink does not exist; {0} is the key path.</summary>
    public const string MessageKeyPlinkKeyFileNotFound = "ErrorSshKeyFileNotFound";

    /// <summary>The clean PuTTY session a Plink tunnel must load could not be prepared; no value is carried.</summary>
    public const string MessageKeyPlinkCleanSessionUnavailable = "ErrorPlinkCleanSessionUnavailable";

    /// <summary>The plink launch could not be prepared safely (the password pipe could not be created); no value is carried.</summary>
    public const string MessageKeyPlinkLaunchPreparationFailed = "ErrorSshLaunchPreparationFailed";

    /// <summary>A validation failure that matches no class above.</summary>
    public const string MessageKeyPlinkValidationFailed = "ErrorTunnelFailed";
}
