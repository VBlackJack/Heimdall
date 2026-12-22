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

namespace Heimdall.Sftp.Tests;

/// <summary>What one batch of deletions reads of the folders it deletes from.</summary>
public sealed class RememberedListingsTests
{
    private readonly RememberedListings<string> _listings = new();
    private readonly object _client = new();
    private readonly List<string> _read = [];
    private List<string> _folder = ["a", "b", "c"];

    private string? Take(string name, object? client = null, string folder = "/srv")
        => _listings.Take(
            client ?? _client,
            folder,
            name,
            path =>
            {
                _read.Add(path);
                return _folder;
            },
            entry => entry);

    [Fact]
    public void SeveralEntriesOfOneFolder_ReadItOnce()
    {
        Assert.Equal("a", Take("a"));
        Assert.Equal("b", Take("b"));
        Assert.Equal("c", Take("c"));

        Assert.Equal(["/srv"], _read);
    }

    [Fact]
    public void ANameThatAppearedSince_ReadsTheFolderAgain()
    {
        Take("a");
        _folder = ["b", "c", "new"];

        Assert.Equal("new", Take("new"));
        Assert.Equal(2, _read.Count);
    }

    [Fact]
    public void AnEntryAskedForTwice_IsReadAgain()
    {
        Take("a");
        _folder = ["b", "c"];

        Assert.Null(Take("a"));
        Assert.Equal(2, _read.Count);
    }

    [Fact]
    public void AReplacedClient_ForgetsWhatTheOldOneListed()
    {
        Take("a");

        Take("b", client: new object());

        Assert.Equal(2, _read.Count);
    }

    [Fact]
    public void EachFolder_IsReadForItself()
    {
        Take("a");
        Take("b", folder: "/etc");

        Assert.Equal(["/srv", "/etc"], _read);
    }
}
