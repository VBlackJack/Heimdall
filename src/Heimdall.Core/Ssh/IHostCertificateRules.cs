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

namespace Heimdall.Core.Ssh;

/// <summary>What the certificate authority and revocation rules say about a presented host certificate.</summary>
public enum HostCertificateDecision
{
    /// <summary>The rules have no say (no certificate authority of theirs signed it): the plain key decides.</summary>
    PlainKeyDecides,

    /// <summary>A trusted certificate authority vouches for the presented key, pinned or not.</summary>
    Trusted,

    /// <summary>The certificate, its signing key or its subject key is revoked.</summary>
    Revoked,

    /// <summary>A trusted authority signed it but it is not valid here, or it cannot be read at all.</summary>
    Invalid,
}

/// <summary>Judges the host certificate a server presented on one connection.</summary>
public interface IHostCertificateRules
{
    /// <summary>Evaluates a certificate for a logical host and port.</summary>
    /// <param name="certificateBlob">The raw certificate as the server sent it; empty when it could not be captured.</param>
    /// <param name="hostKey">The plain public key the server proved it holds.</param>
    /// <param name="host">The logical host the trust is looked up for.</param>
    /// <param name="port">The logical port.</param>
    HostCertificateDecision Evaluate(byte[] certificateBlob, byte[] hostKey, string host, int port);
}
