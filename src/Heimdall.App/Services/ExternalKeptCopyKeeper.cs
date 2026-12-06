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

using System.IO;
using System.Text;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;
using Heimdall.Sftp;

namespace Heimdall.App.Services;

/// <summary>Where an external-editor copy came from, read when a copy is kept.</summary>
/// <param name="ProfileId">The profile the session belongs to.</param>
/// <param name="Host">The server host.</param>
/// <param name="PaneTitle">The title of the pane the file was opened from.</param>
internal sealed record ExternalKeeperContext(string ProfileId, string Host, string PaneTitle);

/// <summary>
/// Keeps the staged copy of an external-editor file in the encrypted recovered-edits store, so a
/// save that never reached the server survives the end of its session and is offered at the next
/// launch.
/// </summary>
/// <remarks>
/// <para>It runs wherever the editor releases a session, possibly on a pool thread, so it reads its
/// context through a snapshot and never touches WPF. A copy that is too large, cannot be read or
/// cannot be stored is reported as such and the editor keeps the plaintext file.</para>
/// <para>Logs carry an exception type, an HResult, a status and the sudo flag: never a path, a host,
/// a file name or a message.</para>
/// </remarks>
internal sealed class ExternalKeptCopyKeeper : IExternalKeptCopyKeeper
{
    private const int EntryIdLength = 32;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly RecoveredEditStore _store;
    private readonly KeptCopyIdentity? _identity;
    private readonly Guid _processId;
    private readonly Func<ExternalKeeperContext> _context;
    private readonly long _maxBytes;
    private readonly ReleasedExternalCopyWatcher? _watcher;
    private readonly ThreadLocal<bool> _lastStored = new(() => false);

    /// <summary>Creates the keeper.</summary>
    /// <param name="store">The encrypted store the copies go to.</param>
    /// <param name="identity">Computes the marker identity of a copy, or null when none is available.</param>
    /// <param name="processId">The identifier of this process, so the launch offer leaves out its own entries.</param>
    /// <param name="context">Reads where the copies come from; may be called from any thread.</param>
    /// <param name="maxBytes">The largest text the store accepts, in UTF-8 bytes.</param>
    /// <param name="watcher">Watches the copies released while their editor may still save them; none when omitted.</param>
    public ExternalKeptCopyKeeper(
        RecoveredEditStore store,
        KeptCopyIdentity? identity,
        Guid processId,
        Func<ExternalKeeperContext> context,
        long maxBytes = RecoveredEditStore.MaxEntryTextBytes,
        ReleasedExternalCopyWatcher? watcher = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _identity = identity;
        _processId = processId;
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _maxBytes = maxBytes;
        _watcher = watcher;
    }

    /// <inheritdoc />
    public string? ComputeIdentity(string remotePath)
    {
        if (_identity is null)
        {
            return null;
        }

        try
        {
            ExternalKeeperContext context = _context();
            return _identity.Compute(context.ProfileId, context.Host, remotePath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"External kept copy identity failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return null;
        }
    }

    /// <inheritdoc />
    public ExternalKeptCopyResult Keep(ExternalKeptCopyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        _lastStored.Value = false;
        KeepOutcome outcome = default;
        try
        {
            outcome = KeepCore(request);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLogger.Warn($"External kept copy could not be read: {ex.GetType().Name} 0x{ex.HResult:X8}");
            outcome = new KeepOutcome(ExternalKeptCopyStatus.Failed, null);
        }

        FileLogger.Info($"External kept copy: {outcome.Status}, sudo {request.IsSudo}");
        _lastStored.Value = outcome.Status == ExternalKeptCopyStatus.Stored;
        return new ExternalKeptCopyResult(outcome.Status, outcome.EntryId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The context is read here, once: the pane that released the copy may be gone when a later save
    /// is kept, so the watcher gets a snapshot and never the function that reads the pane.
    /// </remarks>
    public void WatchReleased(ReleasedExternalCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);

        if (_watcher is null)
        {
            return;
        }

        ExternalKeeperContext snapshot;
        try
        {
            snapshot = _context();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"External kept copy watch context failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return;
        }

        _watcher.Watch(copy, snapshot);
    }

    /// <summary>
    /// Whether the last <see cref="Keep"/> on the calling thread stored its copy. Read once: the
    /// answer is reset by the read.
    /// </summary>
    internal bool TakeLastStored()
    {
        bool stored = _lastStored.Value;
        _lastStored.Value = false;
        return stored;
    }

    private KeepOutcome KeepCore(ExternalKeptCopyRequest request)
    {
        byte[] bytes;
        using (FileStream stream = new(
            request.LocalPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete))
        {
            if (stream.Length > _maxBytes)
            {
                return new KeepOutcome(ExternalKeptCopyStatus.TooLarge, null);
            }

            bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
        }

        RemoteTextFileCodec.DecodeExact(
            bytes,
            out string text,
            out RecoveredEditEncodingKind kind,
            out ReadOnlyMemory<byte> preamble,
            out bool fallback);

        // Latin-1 can be longer in UTF-8 than it was on disk, and the store counts UTF-8 bytes.
        if (StrictUtf8.GetByteCount(text) > _maxBytes)
        {
            return new KeepOutcome(ExternalKeptCopyStatus.TooLarge, null);
        }

        ExternalKeeperContext context = _context();
        RecoveredEditRequest entry = new(
            text,
            DateTimeOffset.UtcNow,
            _processId,
            RecoveredEditReason.ExternalSaveNotSent,
            context.ProfileId,
            context.PaneTitle,
            context.Host,
            request.RemotePath,
            Path.GetFileName(request.RemotePath),
            kind,
            preamble,
            fallback);

        if (IsEntryId(request.ReplaceEntryId))
        {
            return _store.TryWriteOrReplace(request.ReplaceEntryId!, entry)
                ? new KeepOutcome(ExternalKeptCopyStatus.Stored, request.ReplaceEntryId)
                : new KeepOutcome(ExternalKeptCopyStatus.Failed, null);
        }

        return _store.TryWrite(entry, out string newId)
            ? new KeepOutcome(ExternalKeptCopyStatus.Stored, newId)
            : new KeepOutcome(ExternalKeptCopyStatus.Failed, null);
    }

    private static bool IsEntryId(string? id)
        => id is not null && id.Length == EntryIdLength && id.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private readonly record struct KeepOutcome(ExternalKeptCopyStatus Status, string? EntryId);
}
