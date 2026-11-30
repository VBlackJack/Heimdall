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
/// Whether the user declined an SSH agent signing confirmation during the life of one
/// parameter set.
/// </summary>
/// <remarks>
/// A declined key no longer aborts the connection: authentication moves on to the next
/// agent key or sign-in method. The decline must still outlive that connection attempt,
/// because a later retry that is NOT guarded by the confirmation prompt (the Plink
/// fallback, a password retry) would otherwise sign the key the user just refused. The flag
/// is therefore monotonic: it is set once and never cleared for the life of the parameter
/// set. The copies a handler makes for a gateway hop share this instance by reference, so
/// every path that dials with the same parameters sees the same answer.
/// </remarks>
public sealed class SshAgentSigningObservation
{
    private int _declined;

    /// <summary>Whether a signing confirmation was declined since this object was created.</summary>
    public bool AnyDeclined => Volatile.Read(ref _declined) != 0;

    /// <summary>Records a decline. There is no way to take it back.</summary>
    public void RecordDeclined() => Interlocked.Exchange(ref _declined, 1);
}
