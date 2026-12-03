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

/// <summary>The verdict of <see cref="IHostKeyTrustService.TryImportNew"/>.</summary>
public enum HostKeyImportStatus
{
    /// <summary>The host was unknown under every spelling and the key was stored.</summary>
    Imported,

    /// <summary>What is stored already holds the same fingerprint: nothing was written.</summary>
    AlreadyTrusted,

    /// <summary>Something is stored for the host (or the key is revoked): nothing was written.</summary>
    Refused,

    /// <summary>
    /// The only stored thing that holds the key is a pin under a hashed known_hosts token with no main
    /// key (an unattached hashed pin): such a pin never trusts a key by itself, so the key is not
    /// "already trusted" and is not imported either. Nothing was written; the key is confirmed on the
    /// first connection.
    /// </summary>
    RefusedUnattachedHashedPin,

    /// <summary>
    /// The public key blob names another key type than the label it is imported under: nothing was
    /// written, and the key is not a conflict and not a revoked key either.
    /// </summary>
    RefusedKeyTypeMismatch
}

/// <summary>
/// The outcome of importing a host key as a new host.
/// </summary>
/// <param name="Status">What happened.</param>
/// <param name="ConflictingFingerprint">
/// For a refusal, the fingerprint of the stored key that stands in the way (null when the key is
/// refused for another reason, for example because it is revoked, and always null for
/// <see cref="HostKeyImportStatus.RefusedUnattachedHashedPin"/>).
/// </param>
public sealed record HostKeyImportResult(HostKeyImportStatus Status, string? ConflictingFingerprint = null);
