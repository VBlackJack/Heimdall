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

using Heimdall.App.Services;

namespace Heimdall.App.Tests;

/// <summary>Keeps what every saved session was written with, deletion included.</summary>
internal sealed class RecordingPuttySessionRegistry : IPuttySessionRegistry
{
    private readonly InMemoryPuttySessionRegistry _inner = new();

    public List<IReadOnlyList<PuttyRegistryValue>> Writes { get; } = [];

    public IReadOnlyList<string> GetSessionNames() => _inner.GetSessionNames();

    public IReadOnlyList<PuttyRegistryValue>? ReadSession(string sessionName) => _inner.ReadSession(sessionName);

    public void WriteSession(string sessionName, IReadOnlyList<PuttyRegistryValue> values)
    {
        Writes.Add([.. values]);
        _inner.WriteSession(sessionName, values);
    }

    public void DeleteSession(string sessionName) => _inner.DeleteSession(sessionName);
}
