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

namespace Heimdall.Core.Discovery;

/// <summary>
/// Persists the network cartography knowledge base behind an injectable seam,
/// decoupling the ViewModel from the default file-backed static store.
/// </summary>
public interface INetworkKnowledgeBaseStore
{
    /// <summary>
    /// Loads the current knowledge base state.
    /// </summary>
    Task<NetworkKnowledgeBase> LoadAsync();

    /// <summary>
    /// Saves the current knowledge base state.
    /// </summary>
    Task SaveAsync(NetworkKnowledgeBase knowledgeBase);

    /// <summary>
    /// Reads the stored state again, applies <paramref name="change"/> and saves the result, with
    /// no other reader or writer of any store in between.
    /// </summary>
    /// <returns>What <paramref name="change"/> returned.</returns>
    Task<NetworkKnowledgeBase> UpdateAsync(Func<NetworkKnowledgeBase, NetworkKnowledgeBase> change);
}
