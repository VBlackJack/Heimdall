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

using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Security;

namespace Heimdall.Core.Utilities;

/// <summary>Why an unsaved remote edit was kept.</summary>
public enum RecoveredEditReason
{
    /// <summary>The session was torn down to reconnect.</summary>
    Reconnect,

    /// <summary>The workspace was locked.</summary>
    WorkspaceLocked,

    /// <summary>The application was exiting.</summary>
    ApplicationExit,

    /// <summary>The session was closed.</summary>
    Closed,

    /// <summary>
    /// The last save of a file open in an external editor was never sent to the server. The name is
    /// persisted in every entry on disk and must not be renamed.
    /// </summary>
    ExternalSaveNotSent
}

/// <summary>
/// The text encoding a kept edit was read with, as a small closed set the editor maps back to its
/// strict codec instances. A code page number is never stored: resolving one by number would
/// accept encodings the editor never produces.
/// </summary>
public enum RecoveredEditEncodingKind
{
    /// <summary>UTF-8 without a byte order mark.</summary>
    Utf8,

    /// <summary>UTF-8 with a byte order mark.</summary>
    Utf8Bom,

    /// <summary>UTF-16 little endian with a byte order mark.</summary>
    Utf16LittleEndian,

    /// <summary>UTF-16 big endian with a byte order mark.</summary>
    Utf16BigEndian,

    /// <summary>UTF-32 little endian with a byte order mark.</summary>
    Utf32LittleEndian,

    /// <summary>UTF-32 big endian with a byte order mark.</summary>
    Utf32BigEndian,

    /// <summary>Latin-1, used when the bytes were not valid UTF-8.</summary>
    Latin1
}

/// <summary>What a caller hands to the store: the unsaved text and where it came from.</summary>
/// <param name="Text">The unsaved text. Never logged.</param>
/// <param name="CreatedUtc">When the edit was kept.</param>
/// <param name="ProcessId">A GUID identifying the running process, so a launch offer can leave out its own entries.</param>
/// <param name="Reason">Why the edit was kept.</param>
/// <param name="ProfileId">The profile the edit belongs to.</param>
/// <param name="PaneTitle">The title of the pane the edit was in.</param>
/// <param name="Host">The server host.</param>
/// <param name="RemotePath">The remote path of the file.</param>
/// <param name="FileName">The file name.</param>
/// <param name="EncodingKind">The encoding the file was read with.</param>
/// <param name="Preamble">The byte order mark the file started with, possibly empty.</param>
/// <param name="DecodedWithFallback">True when the bytes were not valid UTF-8 and were read as Latin-1.</param>
public sealed record RecoveredEditRequest(
    string Text,
    DateTimeOffset CreatedUtc,
    Guid ProcessId,
    RecoveredEditReason Reason,
    string ProfileId,
    string PaneTitle,
    string Host,
    string RemotePath,
    string FileName,
    RecoveredEditEncodingKind EncodingKind,
    ReadOnlyMemory<byte> Preamble,
    bool DecodedWithFallback);

/// <summary>One kept edit, as listed: its metadata, never its text.</summary>
/// <param name="Id">The opaque identifier, 32 lower-case hexadecimal characters.</param>
/// <param name="CreatedUtc">When the edit was kept.</param>
/// <param name="ProcessId">The process that kept it.</param>
/// <param name="Reason">Why it was kept.</param>
/// <param name="ProfileId">The profile it belongs to.</param>
/// <param name="PaneTitle">The pane title.</param>
/// <param name="Host">The server host.</param>
/// <param name="RemotePath">The remote path of the file.</param>
/// <param name="FileName">The file name.</param>
/// <param name="EncodingKind">The encoding the file was read with.</param>
/// <param name="Preamble">The byte order mark the file started with, possibly empty.</param>
/// <param name="DecodedWithFallback">True when the bytes were read as Latin-1 because they were not valid UTF-8.</param>
/// <param name="Offered">True once the launch offer has shown it.</param>
public sealed record RecoveredEditEntry(
    string Id,
    DateTimeOffset CreatedUtc,
    Guid ProcessId,
    RecoveredEditReason Reason,
    string ProfileId,
    string PaneTitle,
    string Host,
    string RemotePath,
    string FileName,
    RecoveredEditEncodingKind EncodingKind,
    ReadOnlyMemory<byte> Preamble,
    bool DecodedWithFallback,
    bool Offered);

/// <summary>
/// Keeps the unsaved text of a remote edit that a session teardown would otherwise lose, in a
/// folder of the application data that only the current user can open, encrypted for that user,
/// and deleted after a week.
/// </summary>
/// <remarks>
/// The text may hold secrets, so nothing that describes an entry (its text, file name, remote
/// path, host, pane title, or the local path) is ever logged: only an opaque identifier, counts,
/// and an exception type with its HResult. The folder and every file are owner-only by security
/// descriptor, and DPAPI with the current-user scope plus a purpose entropy encrypts both the
/// metadata and the text; the security descriptor does not stop an administrator, DPAPI is what
/// protects the text offline. Every operation is serialized by one lock and none throws.
/// <para>
/// A file is <c>HMRE</c>, a version byte, the length of the metadata blob as a little endian
/// int32, the DPAPI blob of the metadata JSON, then the DPAPI blob of the UTF-8 text.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class RecoveredEditStore
{
    /// <summary>The largest text, in UTF-8 bytes, an entry may hold. A larger one is refused, never truncated.</summary>
    public const int MaxEntryTextBytes = 32 * 1024 * 1024;

    /// <summary>How long a kept edit stays before <see cref="Purge"/> deletes it.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(AppConstants.RecoveredEditsRetentionDays);

    /// <summary>How long a half-written temporary file stays before <see cref="Purge"/> deletes it.</summary>
    public static readonly TimeSpan StrayTempRetention = TimeSpan.FromHours(1);

    /// <summary>The extension of a kept entry.</summary>
    public const string EntryExtension = ".hrec";

    /// <summary>The extension of an entry being written.</summary>
    public const string TempExtension = ".tmp";

    /// <summary>The purpose string mixed into every DPAPI call.</summary>
    public const string EntropyPurpose = "Heimdall.RecoveredEdit.v1";

    private const string IdFormat = "N";
    private const int IdLength = 32;
    private const byte FormatVersion = 1;
    private const int MetaVersion = 1;
    private const int MagicLength = 4;
    private const int LengthFieldBytes = sizeof(int);
    private const int HeaderBytes = MagicLength + sizeof(byte) + LengthFieldBytes;
    private const int MaxMetaBlobBytes = 1024 * 1024;
    private const int BlobOverheadAllowanceBytes = 64 * 1024;
    private const long MaxFileBytes = MaxEntryTextBytes + MaxMetaBlobBytes + BlobOverheadAllowanceBytes;

    private static readonly byte[] Magic = "HMRE"u8.ToArray();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(EntropyPurpose);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    private readonly string _directory;
    private int _cachedCount;
    private int _unreadableCount;

    /// <summary>Creates a store under the data root. Nothing is read or written until it is used.</summary>
    /// <param name="dataRoot">The resolved application data root (the <c>--data-dir</c> override included).</param>
    public RecoveredEditStore(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        _directory = ApplicationDataPathResolver.GetRecoveredEditsDirectory(dataRoot);
    }

    /// <summary>
    /// How many entries the store held after its last operation, from memory: it never touches the
    /// disk, so a command can decide its availability with it.
    /// </summary>
    public int CountCached => Volatile.Read(ref _cachedCount);

    /// <summary>How many files the last listing could not decrypt or parse.</summary>
    public int UnreadableCount => Volatile.Read(ref _unreadableCount);

    /// <summary>Keeps a new entry. Returns false, and keeps nothing, when it cannot be kept safely.</summary>
    /// <param name="request">The text and its origin.</param>
    /// <param name="id">The opaque identifier of the new entry, or an empty string on failure.</param>
    public bool TryWrite(RecoveredEditRequest request, out string id)
    {
        ArgumentNullException.ThrowIfNull(request);

        string newId = Guid.NewGuid().ToString(IdFormat);
        bool written = TryWriteEntry(newId, request, overwrite: false);
        id = written ? newId : string.Empty;
        return written;
    }

    /// <summary>
    /// Keeps the entry <paramref name="id"/>, replacing the caller's own earlier entry of that
    /// identifier atomically, or creating it when it is not there. Only that identifier is touched.
    /// </summary>
    /// <param name="id">An identifier returned by an earlier write.</param>
    /// <param name="request">The text and its origin.</param>
    public bool TryWriteOrReplace(string id, RecoveredEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsValidId(id))
        {
            return false;
        }

        return TryWriteEntry(id, request, overwrite: true);
    }

    /// <summary>
    /// Deletes what has expired, then lists the entries that can be read, newest first. Entries
    /// that cannot be decrypted are skipped and counted in <see cref="UnreadableCount"/>.
    /// </summary>
    /// <param name="now">Current time, so the retention rules can be tested.</param>
    public IReadOnlyList<RecoveredEditEntry> List(DateTimeOffset now)
    {
        lock (_gate)
        {
            PurgeLocked(now);

            List<RecoveredEditEntry> entries = [];
            int unreadable = 0;
            foreach (string path in EnumerateEntryFiles())
            {
                RecoveredEditEntry? entry = TryReadEntry(path);
                if (entry is null)
                {
                    unreadable++;
                }
                else
                {
                    entries.Add(entry);
                }
            }

            Volatile.Write(ref _unreadableCount, unreadable);
            entries.Sort(static (left, right) => right.CreatedUtc.CompareTo(left.CreatedUtc));
            return entries;
        }
    }

    /// <summary>Decrypts and returns the text of an entry, or null when it cannot be read.</summary>
    public string? TryReadText(string id)
    {
        if (!IsValidId(id))
        {
            return null;
        }

        lock (_gate)
        {
            byte[]? plain = null;
            try
            {
                if (!IsDirectoryUsable())
                {
                    return null;
                }

                string path = EntryPath(id);
                if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes)
                {
                    return null;
                }

                byte[] file = File.ReadAllBytes(path);
                if (!TrySplit(file, out int metaOffset, out int metaLength))
                {
                    return null;
                }

                plain = ProtectedData.Unprotect(
                    file.AsSpan(metaOffset + metaLength).ToArray(),
                    Entropy,
                    DataProtectionScope.CurrentUser);
                return StrictUtf8.GetString(plain);
            }
            catch (Exception ex) when (IsStoreFailure(ex))
            {
                LogFailure("Recovered edit could not be read", id, ex);
                return null;
            }
            finally
            {
                if (plain is not null)
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
        }
    }

    /// <summary>Deletes an entry. Returns true when it existed and is gone.</summary>
    public bool Delete(string id)
    {
        if (!IsValidId(id))
        {
            return false;
        }

        lock (_gate)
        {
            try
            {
                if (!IsDirectoryUsable())
                {
                    return false;
                }

                string path = EntryPath(id);
                bool existed = File.Exists(path);
                File.Delete(path);
                RefreshCount();
                return existed && !File.Exists(path);
            }
            catch (Exception ex) when (IsStoreFailure(ex))
            {
                LogFailure("Recovered edit could not be deleted", id, ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Records that the launch offer has shown an entry. The write time, and so the retention
    /// clock, is kept: being offered does not extend an entry's life.
    /// </summary>
    public bool MarkOffered(string id)
    {
        if (!IsValidId(id))
        {
            return false;
        }

        lock (_gate)
        {
            try
            {
                if (!IsDirectoryUsable())
                {
                    return false;
                }

                string path = EntryPath(id);
                if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes)
                {
                    return false;
                }

                DateTime lastWriteUtc = File.GetLastWriteTimeUtc(path);
                byte[] file = File.ReadAllBytes(path);
                if (!TrySplit(file, out int metaOffset, out int metaLength))
                {
                    return false;
                }

                MetaDto meta = DecryptMeta(file.AsSpan(metaOffset, metaLength).ToArray());
                if (meta.Offered)
                {
                    return true;
                }

                meta.Offered = true;
                byte[] metaBlob = EncryptMeta(meta);
                byte[] textBlob = file.AsSpan(metaOffset + metaLength).ToArray();
                Publish(id, metaBlob, textBlob, overwrite: true, lastWriteUtc);
                RefreshCount();
                return true;
            }
            catch (Exception ex) when (IsStoreFailure(ex))
            {
                LogFailure("Recovered edit could not be marked offered", id, ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Deletes entries kept longer than <see cref="Retention"/> and half-written temporary files
    /// older than <see cref="StrayTempRetention"/>, judged by their last write time (temporary files by creation time). Files that are
    /// not the store's own are left alone.
    /// </summary>
    /// <param name="now">Current time, so the retention rules can be tested.</param>
    /// <returns>How many files were deleted.</returns>
    public int Purge(DateTimeOffset now)
    {
        lock (_gate)
        {
            return PurgeLocked(now);
        }
    }

    private bool TryWriteEntry(string id, RecoveredEditRequest request, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(request.Text);

        lock (_gate)
        {
            byte[]? textBytes = null;
            try
            {
                // Strict encoding: a lone surrogate would otherwise become U+FFFD silently and the
                // kept text would differ from what the user typed.
                if (StrictUtf8.GetByteCount(request.Text) > MaxEntryTextBytes)
                {
                    Log("Recovered edit refused: it exceeds the size limit");
                    return false;
                }

                byte[] metaBlob = EncryptMeta(MetaDto.From(request));
                if (metaBlob.Length > MaxMetaBlobBytes)
                {
                    Log("Recovered edit refused: its metadata exceeds the size limit");
                    return false;
                }

                textBytes = StrictUtf8.GetBytes(request.Text);
                byte[] textBlob = ProtectedData.Protect(textBytes, Entropy, DataProtectionScope.CurrentUser);

                Publish(id, metaBlob, textBlob, overwrite, lastWriteUtc: null);
                RefreshCount();
                Log($"Recovered edit stored (id {id})");
                return true;
            }
            catch (Exception ex) when (IsStoreFailure(ex))
            {
                LogFailure("Recovered edit could not be stored", id, ex);
                return false;
            }
            finally
            {
                if (textBytes is not null)
                {
                    CryptographicOperations.ZeroMemory(textBytes);
                }
            }
        }
    }

    /// <summary>
    /// Writes <c>id.tmp</c> with the owner-only security at creation, proves the security, flushes
    /// it to disk and renames it onto the final name. The temporary file never survives a failure.
    /// </summary>
    private void Publish(string id, byte[] metaBlob, byte[] textBlob, bool overwrite, DateTime? lastWriteUtc)
    {
        SecureFileWriter.EnsureOwnerOnlyDirectory(_directory);

        string tempPath = TempPath(id);
        string finalPath = EntryPath(id);
        bool created = false;
        try
        {
            using (FileStream stream = SecureFileWriter.CreateOwnerOnlyFileStream(tempPath))
            {
                created = true;
                Span<byte> header = stackalloc byte[HeaderBytes];
                Magic.CopyTo(header);
                header[MagicLength] = FormatVersion;
                BinaryPrimitives.WriteInt32LittleEndian(header[(MagicLength + sizeof(byte))..], metaBlob.Length);
                stream.Write(header);
                stream.Write(metaBlob);
                stream.Write(textBlob);
                stream.Flush(flushToDisk: true);
            }

            if (lastWriteUtc is DateTime keep)
            {
                File.SetLastWriteTimeUtc(tempPath, keep);
            }

            SecureFileWriter.VerifyOwnerOnlyFile(tempPath);
            File.Move(tempPath, finalPath, overwrite);
        }
        catch
        {
            // Only a temporary file this call created is deleted: a failure to create one (a
            // stray of the same name already there) must not remove somebody else's file.
            if (created)
            {
                TryDelete(tempPath);
            }

            throw;
        }
    }

    private int PurgeLocked(DateTimeOffset now)
    {
        if (!IsDirectoryUsable())
        {
            Volatile.Write(ref _cachedCount, 0);
            return 0;
        }

        int removed = 0;
        string[] files;
        try
        {
            files = Directory.GetFiles(_directory);
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            LogFailure("Recovered edits could not be purged", id: null, ex);
            return 0;
        }

        foreach (string path in files)
        {
            string name = Path.GetFileName(path);
            TimeSpan limit;
            if (IsStoreFileName(name, EntryExtension))
            {
                limit = Retention;
            }
            else if (IsStoreFileName(name, TempExtension))
            {
                limit = StrayTempRetention;
            }
            else
            {
                continue;
            }

            try
            {
                // A temporary file is judged by when it was created: MarkOffered backdates the
                // write time of the one it is about to publish, which is not a stray.
                DateTime stamp = limit == StrayTempRetention
                    ? File.GetCreationTimeUtc(path)
                    : File.GetLastWriteTimeUtc(path);
                if (now - stamp < limit)
                {
                    continue;
                }

                File.Delete(path);
                removed++;
            }
            catch (Exception ex) when (IsStoreFailure(ex))
            {
                LogFailure("Recovered edit could not be purged", id: null, ex);
            }
        }

        RefreshCount();
        if (removed > 0)
        {
            Log($"Recovered edits purged: {removed}");
        }

        return removed;
    }

    private RecoveredEditEntry? TryReadEntry(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[HeaderBytes];
            if (stream.Read(header) != HeaderBytes
                || !header[..MagicLength].SequenceEqual(Magic)
                || header[MagicLength] != FormatVersion)
            {
                return null;
            }

            int metaLength = BinaryPrimitives.ReadInt32LittleEndian(header[(MagicLength + sizeof(byte))..]);
            if (metaLength <= 0 || metaLength > MaxMetaBlobBytes || metaLength > stream.Length - HeaderBytes)
            {
                return null;
            }

            byte[] metaBlob = new byte[metaLength];
            stream.ReadExactly(metaBlob);
            MetaDto meta = DecryptMeta(metaBlob);
            return meta.ToEntry(Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            LogFailure("Recovered edit is unreadable", Path.GetFileNameWithoutExtension(path), ex);
            return null;
        }
    }

    private static bool TrySplit(byte[] file, out int metaOffset, out int metaLength)
    {
        metaOffset = HeaderBytes;
        metaLength = 0;
        if (file.Length <= HeaderBytes
            || !file.AsSpan(0, MagicLength).SequenceEqual(Magic)
            || file[MagicLength] != FormatVersion)
        {
            return false;
        }

        metaLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(MagicLength + sizeof(byte)));
        return metaLength > 0
            && metaLength <= MaxMetaBlobBytes
            && metaLength < file.Length - HeaderBytes;
    }

    private static byte[] EncryptMeta(MetaDto meta)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(meta, JsonOptions);
        try
        {
            return ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }

    private static MetaDto DecryptMeta(byte[] metaBlob)
    {
        byte[] json = ProtectedData.Unprotect(metaBlob, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            MetaDto meta = JsonSerializer.Deserialize<MetaDto>(json, JsonOptions)
                ?? throw new InvalidDataException(UnreadableMessage);
            if (meta.Version != MetaVersion)
            {
                throw new InvalidDataException(UnreadableMessage);
            }

            return meta;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }

    private IEnumerable<string> EnumerateEntryFiles()
    {
        if (!IsDirectoryUsable())
        {
            return [];
        }

        try
        {
            return Directory.GetFiles(_directory)
                .Where(path => IsStoreFileName(Path.GetFileName(path), EntryExtension))
                .ToArray();
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            LogFailure("Recovered edits could not be listed", id: null, ex);
            return [];
        }
    }

    private void RefreshCount()
    {
        try
        {
            Volatile.Write(ref _cachedCount, EnumerateEntryFiles().Count());
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            LogFailure("Recovered edits could not be counted", id: null, ex);
        }
    }

    /// <summary>
    /// True when the folder exists and is a real directory. A junction or symbolic link in its place
    /// would send reads and deletes somewhere else, so it is treated as absent.
    /// </summary>
    private bool IsDirectoryUsable()
    {
        try
        {
            DirectoryInfo directory = new(_directory);
            return directory.Exists
                && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && directory.LinkTarget is null;
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            return false;
        }
    }

    private string EntryPath(string id) => Path.Combine(_directory, id + EntryExtension);

    private string TempPath(string id) => Path.Combine(_directory, id + TempExtension);

    private static bool IsValidId(string? id)
        => id is not null && id.Length == IdLength && id.All(IsLowerHex);

    private static bool IsLowerHex(char c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'f');

    private static bool IsStoreFileName(string name, string extension)
        => name.Length == IdLength + extension.Length
            && name.EndsWith(extension, StringComparison.Ordinal)
            && IsValidId(name[..IdLength]);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            // Nothing more to do; the stray temporary file is purged by age.
        }
    }

    private static bool IsStoreFailure(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or CryptographicException
            or SecurityException
            or NotSupportedException
            or InvalidOperationException
            or InvalidDataException
            or JsonException
            or FormatException
            or ArgumentException
            or OverflowException;

    private static void Log(string message) => FileLogger.Info(message);

    private static void LogFailure(string message, string? id, Exception ex)
    {
        string subject = id is null ? string.Empty : $" (id {id})";
        FileLogger.Warn($"{message}{subject}: {ex.GetType().Name} 0x{ex.HResult:X8}");
    }

    private const string UnreadableMessage = "The recovered edit metadata is not valid.";

    private sealed class MetaDto
    {
        [JsonPropertyName("v")]
        public int Version { get; set; }

        [JsonPropertyName("createdUtc")]
        public DateTimeOffset CreatedUtc { get; set; }

        [JsonPropertyName("processId")]
        public string ProcessId { get; set; } = string.Empty;

        [JsonPropertyName("reason")]
        public RecoveredEditReason Reason { get; set; }

        [JsonPropertyName("profileId")]
        public string ProfileId { get; set; } = string.Empty;

        [JsonPropertyName("paneTitle")]
        public string PaneTitle { get; set; } = string.Empty;

        [JsonPropertyName("host")]
        public string Host { get; set; } = string.Empty;

        [JsonPropertyName("remotePath")]
        public string RemotePath { get; set; } = string.Empty;

        [JsonPropertyName("fileName")]
        public string FileName { get; set; } = string.Empty;

        [JsonPropertyName("encoding")]
        public RecoveredEditEncodingKind Encoding { get; set; }

        [JsonPropertyName("preambleBase64")]
        public string PreambleBase64 { get; set; } = string.Empty;

        [JsonPropertyName("decodedWithFallback")]
        public bool DecodedWithFallback { get; set; }

        [JsonPropertyName("offered")]
        public bool Offered { get; set; }

        internal static MetaDto From(RecoveredEditRequest request) => new()
        {
            Version = MetaVersion,
            CreatedUtc = request.CreatedUtc,
            ProcessId = request.ProcessId.ToString(IdFormat),
            Reason = request.Reason,
            ProfileId = request.ProfileId ?? string.Empty,
            PaneTitle = request.PaneTitle ?? string.Empty,
            Host = request.Host ?? string.Empty,
            RemotePath = request.RemotePath ?? string.Empty,
            FileName = request.FileName ?? string.Empty,
            Encoding = request.EncodingKind,
            PreambleBase64 = Convert.ToBase64String(request.Preamble.Span),
            DecodedWithFallback = request.DecodedWithFallback,
            Offered = false,
        };

        internal RecoveredEditEntry ToEntry(string id) => new(
            id,
            CreatedUtc,
            Guid.ParseExact(ProcessId, IdFormat),
            Reason,
            ProfileId,
            PaneTitle,
            Host,
            RemotePath,
            FileName,
            Encoding,
            Convert.FromBase64String(PreambleBase64),
            DecodedWithFallback,
            Offered);
    }
}
