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
/// The folder listings read during one batch of deletions or uploads, so that looking up several
/// entries of a folder reads it once. An entry is handed out once: asked again, or not found, the folder is
/// read again.
/// </summary>
internal sealed class RememberedListings<TEntry>
    where TEntry : class
{
    private readonly Dictionary<string, Dictionary<string, TEntry>> _folders = new(StringComparer.Ordinal);
    private object? _source;

    /// <summary>
    /// Returns the entry named <paramref name="name"/> in <paramref name="folder"/>, or null when a
    /// fresh listing does not hold it. What another <paramref name="source"/> listed is forgotten.
    /// </summary>
    public TEntry? Take(
        object source,
        string folder,
        string name,
        Func<string, IEnumerable<TEntry>> list,
        Func<TEntry, string> nameOf)
    {
        if (!ReferenceEquals(source, _source))
        {
            _folders.Clear();
            _source = source;
        }

        if (_folders.TryGetValue(folder, out Dictionary<string, TEntry>? known)
            && known.Remove(name, out TEntry? remembered))
        {
            return remembered;
        }

        Dictionary<string, TEntry> listed = new(StringComparer.Ordinal);
        foreach (TEntry entry in list(folder))
        {
            listed.TryAdd(nameOf(entry), entry);
        }

        _folders[folder] = listed;
        return listed.Remove(name, out TEntry? found) ? found : null;
    }
}
