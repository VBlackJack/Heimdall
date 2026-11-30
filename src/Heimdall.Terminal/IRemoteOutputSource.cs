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
/// A session that can say whether the remote end has written anything yet, as opposed to the local
/// process: the first standard output byte of a plink or ssh pipe is the remote shell, while its
/// standard error carries the client's own banner and sign-in lines.
/// </summary>
public interface IRemoteOutputSource
{
    /// <summary>
    /// True once at least one chunk of standard output has been read. Standard error never sets it.
    /// Stays false after an exit or a dispose that saw no standard output.
    /// </summary>
    bool HasReceivedRemoteOutput { get; }
}
