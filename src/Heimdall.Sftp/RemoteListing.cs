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
/// The entries of one remote directory together with how many were left out because their name is
/// not a single clean path segment.
/// </summary>
/// <param name="Entries">The entries that were kept, in listing order.</param>
/// <param name="RefusedNameCount">
/// How many entries were refused for their name (a backslash, a slash, a control character, a blank
/// name). The names themselves are never carried: only the count is reported.
/// </param>
public sealed record RemoteListing(IReadOnlyList<SftpFileInfo> Entries, int RefusedNameCount);

/// <summary>
/// Optional capability of a browser that can say how many names it refused while listing.
/// </summary>
/// <remarks>
/// Kept apart from <see cref="IRemoteBrowser"/> so that a browser without the capability keeps
/// working unchanged. A decorator forwards to its inner browser and answers with a count of zero
/// when the inner browser cannot count.
/// </remarks>
public interface IRemoteListingWithRefusals
{
    /// <summary>Lists a directory and reports how many entry names were refused.</summary>
    /// <param name="path">Remote directory path, or null for the current directory.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<RemoteListing> ListDirectoryWithRefusalsAsync(string? path = null, CancellationToken ct = default);
}
