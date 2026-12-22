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
using System.Text.Json;
using Heimdall.Core.Logging;

namespace Heimdall.App.Services;

/// <summary>
/// What the file browser keeps between runs: the bookmarks of each server and the folder the last
/// download went to.
/// </summary>
public interface ISftpBrowserStateStore
{
    /// <summary>Gets the bookmarked remote paths of one server.</summary>
    /// <param name="endpointKey">The normalized host, port and user of the server.</param>
    IReadOnlyList<string> LoadBookmarks(string endpointKey);

    /// <summary>Replaces the bookmarked remote paths of one server.</summary>
    void SaveBookmarks(string endpointKey, IReadOnlyList<string> bookmarks);

    /// <summary>
    /// Gets the bookmarked remote paths of one server, or <see langword="null"/> when the store
    /// cannot be read: that is not the same as a server with no bookmark.
    /// </summary>
    IReadOnlyList<string>? TryLoadBookmarks(string endpointKey);

    /// <summary>
    /// Adds one path to the bookmarks of a server, keeping what is already stored.
    /// </summary>
    /// <returns>The stored bookmarks, or <see langword="null"/> when the change could not be stored.</returns>
    IReadOnlyList<string>? AddBookmark(string endpointKey, string path);

    /// <summary>
    /// Removes one path from the bookmarks of a server, keeping the others stored.
    /// </summary>
    /// <returns>The stored bookmarks, or <see langword="null"/> when the change could not be stored.</returns>
    IReadOnlyList<string>? RemoveBookmark(string endpointKey, string path);

    /// <summary>Gets the folder the last download went to, or <see langword="null"/> when there is none.</summary>
    string? LoadLastDownloadFolder();

    /// <summary>Remembers the folder a download went to.</summary>
    void SaveLastDownloadFolder(string folder);
}

/// <summary>
/// File-backed <see cref="ISftpBrowserStateStore"/>: one small JSON document in the application's
/// data directory.
/// </summary>
/// <remarks>
/// <para>
/// There is deliberately no parameterless constructor, for the reason the password-preset storage
/// states: the production location is resolved once, in the composition root, and a test cannot
/// reach the operator's own file by constructing the store with nothing.
/// </para>
/// <para>
/// Bookmarks are keyed by server, not by pane: they used to live in memory per pane, so they were
/// lost with the tab and not shared between two panes on the same server. A failed read or write
/// is logged and never raised, because losing a bookmark must not stop a browsing session.
/// </para>
/// </remarks>
public sealed class SftpBrowserStateStore : ISftpBrowserStateStore
{
    private const string FileName = "sftp-browser-state.json";
    private const string TempSuffix = ".tmp";

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _filePath;

    /// <summary>Creates a store rooted in the supplied directory.</summary>
    /// <param name="directoryPath">Where the state file lives.</param>
    public SftpBrowserStateStore(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        _filePath = Path.Combine(directoryPath, FileName);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> LoadBookmarks(string endpointKey)
        => TryLoadBookmarks(endpointKey) ?? [];

    /// <inheritdoc />
    public IReadOnlyList<string>? TryLoadBookmarks(string endpointKey)
    {
        if (string.IsNullOrWhiteSpace(endpointKey))
        {
            return [];
        }

        lock (_gate)
        {
            if (Read() is not { } state)
            {
                return null;
            }

            return state.Bookmarks.TryGetValue(endpointKey, out List<string>? bookmarks)
                ? [.. bookmarks]
                : [];
        }
    }

    /// <inheritdoc />
    public void SaveBookmarks(string endpointKey, IReadOnlyList<string> bookmarks)
    {
        ArgumentNullException.ThrowIfNull(bookmarks);
        if (string.IsNullOrWhiteSpace(endpointKey))
        {
            return;
        }

        lock (_gate)
        {
            if (Read() is not { } state)
            {
                return;
            }

            Replace(state, endpointKey, bookmarks);
            Write(state);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string>? AddBookmark(string endpointKey, string path)
        => ChangeBookmarks(endpointKey, path, static (bookmarks, changed) =>
        {
            if (bookmarks.Contains(changed))
            {
                return false;
            }

            bookmarks.Add(changed);
            return true;
        });

    /// <inheritdoc />
    public IReadOnlyList<string>? RemoveBookmark(string endpointKey, string path)
        => ChangeBookmarks(endpointKey, path, static (bookmarks, changed) => bookmarks.Remove(changed));

    // Read, change and write under one lock: a pane that wrote its own whole list back erased what
    // another pane had added since it loaded.
    private IReadOnlyList<string>? ChangeBookmarks(
        string endpointKey,
        string path,
        Func<List<string>, string, bool> change)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (string.IsNullOrWhiteSpace(endpointKey))
        {
            return null;
        }

        lock (_gate)
        {
            if (Read() is not { } state)
            {
                return null;
            }

            List<string> bookmarks = state.Bookmarks.TryGetValue(endpointKey, out List<string>? stored)
                ? [.. stored]
                : [];
            if (change(bookmarks, path))
            {
                Replace(state, endpointKey, bookmarks);
                if (!Write(state))
                {
                    return null;
                }
            }

            return bookmarks;
        }
    }

    private static void Replace(State state, string endpointKey, IReadOnlyList<string> bookmarks)
    {
        if (bookmarks.Count == 0)
        {
            state.Bookmarks.Remove(endpointKey);
        }
        else
        {
            state.Bookmarks[endpointKey] = [.. bookmarks];
        }
    }

    /// <inheritdoc />
    public string? LoadLastDownloadFolder()
    {
        lock (_gate)
        {
            return Read()?.LastDownloadFolder;
        }
    }

    /// <inheritdoc />
    public void SaveLastDownloadFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        lock (_gate)
        {
            if (Read() is not { } state)
            {
                return;
            }

            state.LastDownloadFolder = folder;
            Write(state);
        }
    }

    // Null when the file is there but cannot be read: writing then would replace what every server
    // had stored with what one pane knows. A corrupt file holds nothing to keep and reads as empty.
    private State? Read()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new State();
            }

            string json = File.ReadAllText(_filePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<State>(json) ?? new State();
        }
        catch (JsonException ex)
        {
            FileLogger.Warn($"[SftpBrowserStateStore] The saved state is corrupt: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return new State();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLogger.Warn($"[SftpBrowserStateStore] The saved state could not be read: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return null;
        }
    }

    private bool Write(State state)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Written beside the file and moved over it, so a crash leaves the old document whole
            // rather than a truncated one.
            string tempPath = _filePath + TempSuffix;
            File.WriteAllText(tempPath, JsonSerializer.Serialize(state, SerializerOptions), new UTF8Encoding(false));
            File.Move(tempPath, _filePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLogger.Warn($"[SftpBrowserStateStore] The state could not be saved: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return false;
        }
    }

    private sealed class State
    {
        public Dictionary<string, List<string>> Bookmarks { get; set; } = new(StringComparer.Ordinal);

        public string? LastDownloadFolder { get; set; }
    }
}
