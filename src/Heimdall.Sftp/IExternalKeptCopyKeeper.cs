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

/// <summary>Why a staged copy is handed to a <see cref="IExternalKeptCopyKeeper"/>.</summary>
public enum ExternalKeepTrigger
{
    /// <summary>The edit session was released (closed, replaced by a re-open, or disposed).</summary>
    Released,

    /// <summary>The application is going away and the session is still live.</summary>
    SessionEnding,
}

/// <summary>What a keeper did with a staged copy.</summary>
public enum ExternalKeptCopyStatus
{
    /// <summary>The copy is stored; the plaintext file is no longer needed unless its editor may still run.</summary>
    Stored,

    /// <summary>The copy is larger than the store accepts: the plaintext file must stay.</summary>
    TooLarge,

    /// <summary>The copy could not be stored: the plaintext file must stay.</summary>
    Failed,
}

/// <summary>A staged copy that must outlive its edit session.</summary>
/// <param name="LocalPath">The staged plaintext copy.</param>
/// <param name="RemotePath">The remote file the copy was staged from.</param>
/// <param name="IsSudo">Whether the copy was read as root.</param>
/// <param name="ReplaceEntryId">The entry an earlier keep of the same remote file produced, or null.</param>
/// <param name="EditorMayStillRun">Whether the editor may still hold the copy open and save it again.</param>
/// <param name="Trigger">Why the copy is handed over.</param>
public sealed record ExternalKeptCopyRequest(
    string LocalPath,
    string RemotePath,
    bool IsSudo,
    string? ReplaceEntryId,
    bool EditorMayStillRun,
    ExternalKeepTrigger Trigger);

/// <summary>A staged copy that was released while its editor may still hold it open.</summary>
/// <param name="LocalPath">The staged plaintext copy, still on disk.</param>
/// <param name="RemotePath">The remote file the copy was staged from.</param>
/// <param name="IsSudo">Whether the copy was read as root.</param>
/// <param name="BaselineLength">The length of the copy when it was released.</param>
/// <param name="BaselineWriteUtc">The write time of the copy when it was released.</param>
public sealed record ReleasedExternalCopy(
    string LocalPath,
    string RemotePath,
    bool IsSudo,
    long BaselineLength,
    DateTime BaselineWriteUtc);

/// <summary>The outcome of a keep.</summary>
/// <param name="Status">What happened.</param>
/// <param name="EntryId">The id of the stored entry when <paramref name="Status"/> is <see cref="ExternalKeptCopyStatus.Stored"/>.</param>
public sealed record ExternalKeptCopyResult(ExternalKeptCopyStatus Status, string? EntryId);

/// <summary>
/// Keeps a staged copy of an external-editor file somewhere safer than a plaintext folder. This
/// assembly defines the seam; the application implements it, because the store it writes to is
/// not available here.
/// </summary>
public interface IExternalKeptCopyKeeper
{
    /// <summary>
    /// The identity that marks a kept copy of a remote file, or null when none can be computed.
    /// </summary>
    /// <param name="remotePath">The remote file.</param>
    string? ComputeIdentity(string remotePath);

    /// <summary>Stores a staged copy. Called outside the editor's registry lock, one call at a time.</summary>
    /// <param name="request">The copy and why it is handed over.</param>
    ExternalKeptCopyResult Keep(ExternalKeptCopyRequest request);

    /// <summary>
    /// Watches a released copy whose editor may still save it: a later save is kept like an unsent
    /// one, for as long as the application runs. Must not throw, must not block, and sends nothing
    /// to the server.
    /// </summary>
    /// <param name="copy">The released copy and its state at release.</param>
    void WatchReleased(ReleasedExternalCopy copy);
}
