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
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Configuration;

namespace Heimdall.App.Services;

/// <summary>
/// Keeps the diagram the editor holds on disk, so work survives a crash.
/// </summary>
/// <remarks>
/// <para>The editor reports its content on every change, but that only ever
/// reached memory: if the application went away, so did everything since the
/// last explicit save. A draft is written beside the application's other data
/// and removed as soon as the document reaches its real file, so a draft that
/// is still there on open means the previous run did not finish.</para>
/// <para>A draft is keyed by the document's path, hashed, so two diagrams open
/// in two panes never overwrite one another's draft and no file name has to be
/// derived from a path. The unsaved document has its own key.</para>
/// </remarks>
internal sealed class DiagramDraftStore
{
    private const string DraftDirectoryName = "diagram-drafts";
    private const string DraftExtension = ".drawio";
    private const string UnsavedKey = "unsaved";
    private const string TempExtension = ".tmp";

    private readonly string _directory;

    /// <summary>Creates a store under the application's own data directory.</summary>
    public DiagramDraftStore()
        : this(Path.Combine(ApplicationDataPathResolver.Resolve(), DraftDirectoryName))
    {
    }

    /// <summary>Creates a store rooted at <paramref name="directory"/>, for tests.</summary>
    public DiagramDraftStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    /// <summary>The file a document's draft is written to.</summary>
    public string DraftPathFor(string? documentPath)
    {
        return Path.Combine(_directory, KeyFor(documentPath) + DraftExtension);
    }

    /// <summary>
    /// Writes the draft for <paramref name="documentPath"/>, replacing any previous one.
    /// </summary>
    /// <returns>True when the draft reached the disk.</returns>
    public bool TryWrite(string? documentPath, string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);

        try
        {
            Directory.CreateDirectory(_directory);
            WriteUtf8Atomic(DraftPathFor(documentPath), xml);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Core.Logging.FileLogger.Warn($"[DiagramEditor] Could not write the draft: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
    }

    /// <summary>
    /// Replaces the application's own file <paramref name="path"/> through a restricted temporary
    /// file so a failure leaves the previous file intact. The bytes are UTF-8 with a byte order mark.
    /// </summary>
    public static void WriteUtf8Atomic(string path, string text)
    {
        Core.Security.SecureFileWriter.WriteBytesAtomic(path, Utf8WithByteOrderMark(text));
    }

    /// <summary>
    /// Replaces the user's own document <paramref name="path"/>. The temporary file is created
    /// beside it with the folder's inherited permissions and moved over the target, so the
    /// document keeps the permissions the user's folder gives it. When the folder refuses the
    /// temporary file the document is written in place, as it was before.
    /// </summary>
    public static void WriteUserDocument(string path, string text)
    {
        byte[] bytes = Utf8WithByteOrderMark(text);
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)!;
        string tempPath = Path.Combine(
            directory, $"{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}{TempExtension}");

        try
        {
            File.WriteAllBytes(tempPath, bytes);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            DeleteQuietly(tempPath);
            Core.Logging.FileLogger.Warn(
                $"[DiagramEditor] Could not stage the document beside its target ({ex.GetType().Name}); writing it in place.");
            File.WriteAllBytes(fullPath, bytes);
            return;
        }

        try
        {
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            DeleteQuietly(tempPath);
            throw;
        }
    }

    private static byte[] Utf8WithByteOrderMark(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        byte[] preamble = Encoding.UTF8.GetPreamble();
        byte[] body = Encoding.UTF8.GetBytes(text);
        byte[] bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary file is not worth masking the original failure.
        }
    }

    /// <summary>
    /// Reads the draft left for <paramref name="documentPath"/> by a previous run.
    /// </summary>
    /// <returns>The draft, or null when there is none or it cannot be read.</returns>
    public string? TryRead(string? documentPath)
    {
        try
        {
            var path = DraftPathFor(documentPath);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Core.Logging.FileLogger.Warn($"[DiagramEditor] Could not read the draft: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return null;
        }
    }

    /// <summary>Removes the draft, which a successful save makes pointless.</summary>
    public void Discard(string? documentPath)
    {
        try
        {
            var path = DraftPathFor(documentPath);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Core.Logging.FileLogger.Warn($"[DiagramEditor] Could not discard the draft: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }

    /// <summary>
    /// A stable file-name-safe key for a document path. Hashed rather than
    /// escaped: a path can be longer than a file name may be, and two paths
    /// differing only in case must not collide on a case-insensitive volume.
    /// </summary>
    private static string KeyFor(string? documentPath)
    {
        if (string.IsNullOrWhiteSpace(documentPath))
        {
            return UnsavedKey;
        }

        var normalized = Path.GetFullPath(documentPath).ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }
}
