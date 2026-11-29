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

namespace Heimdall.Sftp;

/// <summary>
/// Raised before a command is sent through the account's login shell when that shell is fish, whose
/// quoting Heimdall does not write.
/// </summary>
/// <remarks>
/// Deliberately not an <see cref="IOException"/> or an <see cref="InvalidOperationException"/>: the
/// callers map those to "exec unavailable" or retry them as root, and neither is true here. The
/// message carries no user, host or path.
/// </remarks>
public sealed class RemoteLoginShellUnsupportedException : Exception
{
    private const string SafeMessage = "The remote login shell is not supported for this operation.";

    /// <summary>Initializes the exception.</summary>
    public RemoteLoginShellUnsupportedException()
        : base(SafeMessage)
    {
    }
}
