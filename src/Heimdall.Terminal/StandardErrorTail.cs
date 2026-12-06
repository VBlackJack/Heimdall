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

namespace Heimdall.Terminal;

/// <summary>
/// The last lines a process wrote to its standard error, with whether standard output spoke after
/// them.
/// </summary>
/// <param name="Lines">
/// The non-empty lines of the newest standard error bytes, oldest first, with line breaks removed.
/// Sensitive by nature (a client prints the account name it signs in with): for a classifier,
/// never for a log.
/// </param>
/// <param name="OutputFollowedLastError">
/// True when a standard output chunk was read after the last standard error chunk. A process that
/// kept writing normally after its last error did not end because of it.
/// </param>
public sealed record StandardErrorTail(IReadOnlyList<string> Lines, bool OutputFollowedLastError)
{
    /// <summary>A tail with nothing in it.</summary>
    public static StandardErrorTail Empty { get; } = new([], false);
}
